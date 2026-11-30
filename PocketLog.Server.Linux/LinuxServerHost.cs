using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PocketLog.Shared;

namespace PocketLog.Server.Linux
{
    public sealed class LinuxServerHost
    {
        private readonly IPocketLogStore store;
        private readonly int tcpPort;
        private readonly int udpPort;
        private readonly string tlsCertPath;
        private readonly ServerRateLimiter rateLimiter;

        private TcpListener? tcpListener;
        private UdpClient? udpDiscovery;
        private X509Certificate2? serverCertificate;
        private volatile bool isRunning;
        private int broadcastState; // 0 = idle, 1 = pending flush, 2 = dirty during flush

        private readonly ConcurrentDictionary<TcpClient, int> connectedClients = new();
        private readonly ConcurrentDictionary<TcpClient, Stream> clientStreams = new();
        private readonly ConcurrentDictionary<TcpClient, SemaphoreSlim> clientSendLocks = new();

        public LinuxServerHost(
            IPocketLogStore store,
            int tcpPort = 8888,
            int udpPort = 8889,
            string? tlsCertPath = null,
            ServerRateLimiter? rateLimiter = null)
        {
            this.store = store;
            this.tcpPort = tcpPort;
            this.udpPort = udpPort;
            this.tlsCertPath = string.IsNullOrWhiteSpace(tlsCertPath)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ServerData", "pocketlog_tls.pfx")
                : tlsCertPath;
            this.rateLimiter = rateLimiter ?? new ServerRateLimiter();
        }

        private static void Log(string msg)
        {
            Console.WriteLine($"[{ServerCommon.NowVn():yyyy-MM-dd HH:mm:ss}] {msg}");
        }

        public async Task RunAsync(CancellationToken ct)
        {
            store.EnsureDatabaseSetup();
            Log($"✓ Đã khởi tạo CSDL thành công: {store.BackendDescription}");

            serverCertificate = TlsHelper.GetOrCreateServerCertificate(tlsCertPath);
            string certThumb = serverCertificate.GetCertHashString(HashAlgorithmName.SHA256);
            Log($"🔒 Đã bật mã hóa TLS 1.2/1.3 (SHA-256: {certThumb[..16]}...).");

            tcpListener = new TcpListener(IPAddress.Any, tcpPort);
            tcpListener.Start();
            isRunning = true;
            Log($"✓ Đã mở cổng TCP {tcpPort} (TLS). Sẵn sàng nhận kết nối từ PocketLog.Client...");

            StartUdpDiscoveryLoop(ct);

            using var reg = ct.Register(Stop);

            try
            {
                while (isRunning && !ct.IsCancellationRequested)
                {
                    TcpClient client = await tcpListener.AcceptTcpClientAsync(ct);
                    string remoteIp = ServerRateLimiter.NormalizeIp(((IPEndPoint?)client.Client.RemoteEndPoint)?.Address);
                    if (!rateLimiter.TryAcquireConnection(remoteIp))
                    {
                        if (rateLimiter.ShouldLogReject(remoteIp))
                            Log($"🛡 Từ chối kết nối vượt giới hạn / spam handshake từ IP {remoteIp}.");
                        try { client.Close(); } catch { }
                        continue;
                    }

                    client.NoDelay = true;
                    connectedClients[client] = 0;
                    _ = Task.Run(() => HandleClientAsync(client, remoteIp, ct), CancellationToken.None);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) when (!isRunning || ct.IsCancellationRequested) { }
            finally
            {
                Stop();
            }
        }

        public void Stop()
        {
            if (!isRunning) return;
            isRunning = false;

            try { udpDiscovery?.Close(); } catch { }
            udpDiscovery = null;

            try { tcpListener?.Stop(); } catch { }
            tcpListener = null;

            foreach (var st in clientStreams.Values.ToList())
            {
                try { st.Dispose(); } catch { }
            }
            clientStreams.Clear();

            foreach (var c in connectedClients.Keys.ToList())
            {
                try { c.Close(); } catch { }
            }
            connectedClients.Clear();
            foreach (var sem in clientSendLocks.Values.ToList())
            {
                try { sem.Dispose(); } catch { }
            }
            clientSendLocks.Clear();
            try { serverCertificate?.Dispose(); } catch { }
            serverCertificate = null;
            Log("⏹ Đã dừng PocketLog Linux Server an toàn.");
        }

        private void StartUdpDiscoveryLoop(CancellationToken ct)
        {
            if (udpPort <= 0) return;
            try
            {
                udpDiscovery = new UdpClient(udpPort) { EnableBroadcast = true };
                Log($"📡 Đã mở cổng UDP {udpPort} (Broadcast Discovery).");

                _ = Task.Run(async () =>
                {
                    while (isRunning && udpDiscovery != null && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            var result = await udpDiscovery.ReceiveAsync(ct);
                            string msg = Encoding.UTF8.GetString(result.Buffer).Trim();
                            if (msg == "POCKETLOG_DISCOVER_REQ")
                            {
                                string udpIp = ServerRateLimiter.NormalizeIp(result.RemoteEndPoint.Address);
                                if (!rateLimiter.AllowUdpDiscovery(udpIp)) continue;
                                string reply = $"POCKETLOG_DISCOVER_RES|{tcpPort}|{Environment.MachineName}";
                                byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                                await udpDiscovery.SendAsync(replyBytes, replyBytes.Length, result.RemoteEndPoint);
                            }
                        }
                        catch
                        {
                            if (!isRunning || ct.IsCancellationRequested) break;
                        }
                    }
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log($"⚠ Không mở cổng UDP {udpPort} (không ảnh hưởng kết nối TCP {tcpPort}): {ex.Message}");
            }
        }

        private async Task HandleClientAsync(TcpClient client, string remoteIp, CancellationToken ct)
        {
            string remoteEp = remoteIp;
            try { remoteEp = client.Client.RemoteEndPoint?.ToString() ?? remoteIp; } catch { }
            string connKey = Guid.NewGuid().ToString("N");

            SslStream? sslStream = null;
            bool handshakeSucceeded = false;
            int preAuthInvalidCount = 0;
            try
            {
                if (serverCertificate == null)
                    throw new InvalidOperationException("Chưa khởi tạo chứng chỉ TLS trên máy chủ.");

                sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    hsCts.CancelAfter(8000);
                    await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = serverCertificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = TlsHelper.SupportedTlsProtocols,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                    }, hsCts.Token);
                }
                handshakeSucceeded = true;

                clientStreams[client] = sslStream;
                long connectTickMs = Environment.TickCount64;
                while (client.Connected && isRunning && !ct.IsCancellationRequested)
                {
                    bool isAuthed = connectedClients.TryGetValue(client, out int authUid) && authUid > 0;
                    int maxBytes = isAuthed ? 12 * 1024 * 1024 : 64 * 1024;

                    TcpPacket? packet;
                    if (!isAuthed)
                    {
                        long remainingMs = 20_000 - (Environment.TickCount64 - connectTickMs);
                        if (remainingMs <= 0) break;
                        using var preAuthCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        preAuthCts.CancelAfter((int)remainingMs);
                        var readTask = TcpPacketHelper.ReadPacketAsync(sslStream, maxBytes);
                        var completed = await Task.WhenAny(readTask, Task.Delay(Timeout.Infinite, preAuthCts.Token));
                        if (completed != readTask) break;
                        packet = await readTask;
                    }
                    else
                    {
                        packet = await TcpPacketHelper.ReadPacketAsync(sslStream, maxBytes);
                    }

                    if (packet == null) break;

                    if (!isAuthed && packet.Type != PacketType.LOGIN_REQ)
                    {
                        preAuthInvalidCount++;
                        if (preAuthInvalidCount >= 3) break;
                        continue;
                    }

                    PacketRateDecision decision = rateLimiter.CheckPacketRate(connKey, isAuthed ? authUid : 0, packet.Type);
                    if (decision == PacketRateDecision.DisconnectFlooder)
                    {
                        Log($"🛡 Ngắt kết nối spam từ {remoteEp} (User#{authUid}, packet={packet.Type}).");
                        break;
                    }
                    if (decision == PacketRateDecision.DropThrottled)
                    {
                        await SendRateLimitFeedbackAsync(client, packet.Type);
                        continue;
                    }

                    await ProcessPacketAsync(client, remoteIp, packet);
                }
            }
            catch (Exception ex)
            {
                if (!handshakeSucceeded)
                {
                    if (rateLimiter.RecordHandshakeFailureShouldLog(remoteIp) && isRunning && !ct.IsCancellationRequested)
                        Log($"⚠ Lỗi bắt tay TLS từ {remoteEp}: {ex.Message}");
                }
                else if (isRunning && !ct.IsCancellationRequested)
                {
                    Log($"⚠ Ngắt kết nối từ {remoteEp}: {ex.Message}");
                }
            }
            finally
            {
                bool hadLoggedIn = connectedClients.TryRemove(client, out int loggedUid) && loggedUid > 0;
                clientStreams.TryRemove(client, out _);
                rateLimiter.ReleaseConnection(remoteIp);
                rateLimiter.RemoveConnectionBuckets(connKey);
                if (clientSendLocks.TryRemove(client, out var sem))
                {
                    try { sem.Dispose(); } catch { }
                }
                try { sslStream?.Dispose(); } catch { }
                try { client.Close(); } catch { }

                if (hadLoggedIn && isRunning && !ct.IsCancellationRequested)
                {
                    await BroadcastRefreshToAllClientsAsync();
                }
            }
        }

        private async Task SendRateLimitFeedbackAsync(TcpClient client, string packetType)
        {
            const string msg = "Bạn thao tác quá nhanh! Vui lòng chờ vài giây rồi thử lại.";
            switch (packetType)
            {
                case PacketType.LOGIN_REQ:
                    await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.LOGIN_RES, new LoginResponseDto { Success = false, Message = msg }));
                    break;
                case PacketType.ADD_FRIEND_REQ:
                case PacketType.REMOVE_FRIEND_REQ:
                case PacketType.RESPOND_FRIEND_REQ:
                    await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.ADD_FRIEND_RES, new AddFriendResponseDto { Success = false, Message = msg }));
                    break;
                case PacketType.UPDATE_PROFILE_REQ:
                    await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.UPDATE_PROFILE_RES, new UpdateProfileResponseDto { Success = false, Message = msg }));
                    break;
            }
        }

        private async Task ProcessPacketAsync(TcpClient client, string remoteIp, TcpPacket packet)
        {
            try
            {
                if (packet.Type != PacketType.LOGIN_REQ &&
                    (!connectedClients.TryGetValue(client, out int authUid) || authUid <= 0))
                {
                    Log($"⚠ Bỏ qua gói {packet.Type} từ client chưa đăng nhập.");
                    return;
                }

                switch (packet.Type)
                {
                    case PacketType.LOGIN_REQ:
                        {
                            if (connectedClients.TryGetValue(client, out int alreadyUid) && alreadyUid > 0)
                                break;

                            var req = packet.GetPayload<LoginRequestDto>();
                            if (rateLimiter.IsAuthFailureBlocked(remoteIp) || !rateLimiter.AllowAuthAttempt(remoteIp, req?.IsRegister == true))
                            {
                                await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.LOGIN_RES, new LoginResponseDto
                                {
                                    Success = false,
                                    Message = "Quá nhiều yêu cầu từ IP này! Vui lòng đợi ít phút rồi thử lại."
                                }));
                                break;
                            }

                            var res = store.HandleLogin(req);
                            if (res.Success) connectedClients[client] = res.UserId;
                            else rateLimiter.RecordAuthFailure(remoteIp);

                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.LOGIN_RES, res));

                            if (res.Success)
                            {
                                string actionTxt = (req?.IsRegister == true) ? "đăng ký mới & đăng nhập" : "đăng nhập";
                                Log($"🔑 [{res.FullName}] (ID={res.UserId}, IP={remoteIp}) đã {actionTxt}.");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            else
                            {
                                Log($"⚠ Từ chối xác thực '{req?.Username}' ({remoteIp}): {res.Message}");
                            }
                            break;
                        }

                    case PacketType.SYNC_REQ:
                        {
                            int userId = connectedClients[client];
                            var onlineSet = connectedClients.Values.Where(id => id > 0).ToHashSet();
                            var syncData = store.BuildSyncDataForUser(userId, onlineSet);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                            break;
                        }

                    case PacketType.CREATE_POST_REQ:
                        {
                            var postDto = packet.GetPayload<PostDto>();
                            if (postDto == null) break;
                            postDto.AuthorId = connectedClients[client];
                            store.SaveNewPost(postDto);
                            Log($"📸 [{postDto.AuthorName}] vừa đăng ảnh mới: {postDto.NoteTop}");
                            await BroadcastRefreshToAllClientsAsync();
                            break;
                        }

                    case PacketType.ADD_FRIEND_REQ:
                        {
                            var req = packet.GetPayload<AddFriendRequestDto>();
                            if (req == null) break;
                            req.RequesterId = connectedClients[client];
                            var res = store.AddFriend(req);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.ADD_FRIEND_RES, res));
                            if (res.Success)
                            {
                                Log($"👥 User#{req.RequesterId} kết bạn thành công với '{req.TargetKeyword}'");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            break;
                        }

                    case PacketType.REMOVE_FRIEND_REQ:
                        {
                            var req = packet.GetPayload<AddFriendRequestDto>();
                            if (req == null) break;
                            req.RequesterId = connectedClients[client];
                            var res = store.RemoveFriend(req);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.ADD_FRIEND_RES, res));
                            if (res.Success)
                            {
                                Log($"💔 User#{req.RequesterId} đã hủy kết bạn với '{req.TargetKeyword}'");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            break;
                        }

                    case PacketType.UPLOAD_PROOF_REQ:
                        {
                            var req = packet.GetPayload<UploadProofRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            store.SaveProofImage(req);
                            Log($"🧾 Đã nhận ảnh bill chuyển khoản cho khoản chia #{req.SplitId}");
                            await BroadcastRefreshToAllClientsAsync();
                            break;
                        }

                    case PacketType.VERIFY_BILL_REQ:
                        {
                            var req = packet.GetPayload<VerifyBillRequestDto>();
                            if (req == null) break;
                            store.VerifySplitBill(req);
                            Log($"✓ [{req.VerifierName}] đã xác nhận hoàn tất khoản chia #{req.SplitId}");
                            await BroadcastRefreshToAllClientsAsync();
                            break;
                        }

                    case PacketType.UPDATE_BUDGET_REQ:
                        {
                            var req = packet.GetPayload<UpdateBudgetRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            store.UpdateUserBudget(req);
                            Log($"💰 User#{req.UserId} cập nhật tổng hạn mức: {req.NewMonthlyBudget:N0}đ");
                            var onlineSet = connectedClients.Values.Where(id => id > 0).ToHashSet();
                            var syncData = store.BuildSyncDataForUser(req.UserId, onlineSet);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                            break;
                        }

                    case PacketType.UPDATE_CATEGORY_BUDGET_REQ:
                        {
                            var req = packet.GetPayload<UpdateCategoryBudgetRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            store.UpdateCategoryBudget(req);
                            Log($"📊 User#{req.UserId} đặt hạn mức '{req.Category}': {req.NewLimit:N0}đ");
                            var onlineSet = connectedClients.Values.Where(id => id > 0).ToHashSet();
                            var syncData = store.BuildSyncDataForUser(req.UserId, onlineSet);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                            break;
                        }

                    case PacketType.RESPOND_FRIEND_REQ:
                        {
                            var req = packet.GetPayload<RespondFriendRequestDto>();
                            if (req == null) break;
                            req.AddresseeId = connectedClients[client];
                            var res = store.RespondFriendRequest(req);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.ADD_FRIEND_RES, res));
                            if (res.Success)
                            {
                                Log($"🤝 User#{req.AddresseeId} {(req.Accept ? "chấp nhận" : "từ chối")} lời mời của User#{req.RequesterId}");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            break;
                        }

                    case PacketType.TOGGLE_LIKE_REQ:
                        {
                            var req = packet.GetPayload<ToggleLikeRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            bool liked = store.TogglePostLike(req);
                            Log($"❤️ User#{req.UserId} {(liked ? "thích" : "bỏ thích")} bài #{req.PostId}");
                            await BroadcastRefreshToAllClientsAsync();
                            break;
                        }

                    case PacketType.SEND_CHAT_REQ:
                        {
                            var req = packet.GetPayload<SendChatRequestDto>();
                            if (req == null) break;
                            req.SenderId = connectedClients[client];
                            var msg = store.SaveChatMessage(req);
                            if (msg != null)
                            {
                                Log($"💬 Chat User#{msg.SenderId} -> User#{msg.ReceiverId}");
                                await SendToUsersSafeAsync(TcpPacket.Create(PacketType.CHAT_MESSAGE_PUSH, msg), msg.SenderId, msg.ReceiverId);
                            }
                            break;
                        }

                    case PacketType.MARK_CHAT_READ_REQ:
                        {
                            var req = packet.GetPayload<MarkChatReadRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            store.MarkChatRead(req);
                            break;
                        }

                    case PacketType.UPDATE_PROFILE_REQ:
                        {
                            var req = packet.GetPayload<UpdateProfileRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            UpdateProfileResponseDto res;
                            try
                            {
                                res = store.UpdateUserProfile(req);
                            }
                            catch (Exception ex)
                            {
                                res = new UpdateProfileResponseDto
                                {
                                    Success = false,
                                    Message = "Lỗi máy chủ khi cập nhật hồ sơ: " + ex.Message
                                };
                            }
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.UPDATE_PROFILE_RES, res));
                            if (res.Success)
                            {
                                Log($"👤 User#{req.UserId} cập nhật hồ sơ: [{res.FullName}] (@{res.Username})");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            break;
                        }

                    case PacketType.DELETE_POST_REQ:
                        {
                            var req = packet.GetPayload<DeletePostRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            if (store.DeletePost(req))
                            {
                                Log($"🗑 User#{req.UserId} đã xóa bài viết #{req.PostId}");
                                await BroadcastRefreshToAllClientsAsync();
                            }
                            break;
                        }

                    case PacketType.RESET_EXPENSE_REQ:
                        {
                            var req = packet.GetPayload<ResetExpenseRequestDto>();
                            if (req == null) break;
                            req.UserId = connectedClients[client];
                            store.ResetUserExpenses(req);
                            Log($"🔄 User#{req.UserId} đã reset chu kỳ chi tiêu tháng");
                            var onlineSet = connectedClients.Values.Where(id => id > 0).ToHashSet();
                            var syncData = store.BuildSyncDataForUser(req.UserId, onlineSet);
                            await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                            break;
                        }

                    default:
                        Log($"⚠ Gói tin không được hỗ trợ: {packet.Type}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Log($"❌ Lỗi xử lý gói {packet.Type}: {ex.Message}");
            }
        }

        private async Task SendToUsersSafeAsync(TcpPacket packet, params int[] userIds)
        {
            if (userIds == null || userIds.Length == 0) return;
            var targets = new HashSet<int>(userIds);
            var tasks = new List<Task>();
            foreach (var kv in connectedClients)
            {
                if (kv.Value > 0 && targets.Contains(kv.Value))
                {
                    tasks.Add(SendToClientSafeAsync(kv.Key, packet));
                }
            }
            if (tasks.Count > 0) await Task.WhenAll(tasks);
        }

        private async Task SendToClientSafeAsync(TcpClient client, TcpPacket packet)
        {
            if (client == null || !client.Connected) return;
            if (!clientStreams.TryGetValue(client, out Stream? stream)) return;
            var sendLock = clientSendLocks.GetOrAdd(client, _ => new SemaphoreSlim(1, 1));
            await sendLock.WaitAsync();
            try
            {
                if (client.Connected && clientStreams.TryGetValue(client, out stream))
                {
                    await TcpPacketHelper.SendPacketAsync(stream, packet);
                }
            }
            catch { }
            finally
            {
                sendLock.Release();
            }
        }

        private Task BroadcastRefreshToAllClientsAsync()
        {
            if (!isRunning) return Task.CompletedTask;

            int prev = Interlocked.CompareExchange(ref broadcastState, 1, 0);
            if (prev == 0)
            {
                _ = FlushCoalescedBroadcastAsync();
            }
            else if (prev == 1)
            {
                Interlocked.CompareExchange(ref broadcastState, 2, 1);
            }
            return Task.CompletedTask;
        }

        private async Task FlushCoalescedBroadcastAsync()
        {
            try
            {
                await Task.Delay(120);
                while (isRunning)
                {
                    Interlocked.Exchange(ref broadcastState, 1);
                    var refreshPacket = TcpPacket.Create(PacketType.REFRESH_BROADCAST, "SYNC");
                    var tasks = new List<Task>();
                    foreach (var kv in connectedClients)
                    {
                        if (kv.Value > 0)
                        {
                            tasks.Add(SendToClientSafeAsync(kv.Key, refreshPacket));
                        }
                    }
                    if (tasks.Count > 0)
                    {
                        await Task.WhenAll(tasks);
                    }

                    if (Interlocked.CompareExchange(ref broadcastState, 0, 1) == 1)
                    {
                        break;
                    }
                    await Task.Delay(80);
                }
            }
            catch
            {
                Interlocked.Exchange(ref broadcastState, 0);
            }
        }
    }
}
