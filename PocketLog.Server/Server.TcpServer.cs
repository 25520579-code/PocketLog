using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketLog.Shared;

namespace PocketLog.Server
{
    public partial class Server
    {
        private UdpClient? udpDiscoveryServer;
        private const int DiscoveryUdpPort = 8889;

        private void StartTcpServer()
        {
            if (isRunning) return;
            try
            {
                string certPath = Path.Combine(storageFolder, "pocketlog_tls.pfx");
                serverCertificate = TlsHelper.GetOrCreateServerCertificate(certPath);
                string certThumb = serverCertificate.GetCertHashString(HashAlgorithmName.SHA256);

                tcpListener = new TcpListener(IPAddress.Any, 8888);
                tcpListener.Start();
                isRunning = true;

                lblStatus.Text = "● SERVER ĐANG HOẠT ĐỘNG (PORT 8888 • TLS)";
                lblStatus.ForeColor = Color.FromArgb(46, 204, 113);
                btnToggleServer.Text = "⏹ Dừng Server";
                btnToggleServer.BackColor = Color.FromArgb(192, 57, 43);

                Log($"🔒 Đã bật mã hóa TLS 1.2/1.3 (SHA-256: {certThumb[..16]}...).");
                Log("✓ Đã mở cổng TCP 8888 (TLS). Sẵn sàng nhận kết nối...");

                Task.Run(async () =>
                {
                    while (isRunning && tcpListener != null)
                    {
                        try
                        {
                            TcpClient client = await tcpListener.AcceptTcpClientAsync();
                            connectedClients[client] = 0;
                            RefreshOnlineListUI();
                            Log($"+ Máy mới kết nối: {client.Client.RemoteEndPoint}");
                            _ = Task.Run(() => HandleClientAsync(client));
                        }
                        catch
                        {
                            if (!isRunning) break;
                        }
                    }
                });

                StartUdpDiscoveryServer();
            }
            catch (Exception ex)
            {
                Log("❌ Không thể mở cổng 8888: " + ex.Message);
            }
        }

        private void StartUdpDiscoveryServer()
        {
            StopUdpDiscoveryServer();
            try
            {
                udpDiscoveryServer = new UdpClient(DiscoveryUdpPort);
                udpDiscoveryServer.EnableBroadcast = true;
                Log($"📡 Đã mở cổng UDP {DiscoveryUdpPort} (Broadcast Discovery).");

                Task.Run(async () =>
                {
                    while (isRunning && udpDiscoveryServer != null)
                    {
                        try
                        {
                            UdpReceiveResult result = await udpDiscoveryServer.ReceiveAsync();
                            string msg = Encoding.UTF8.GetString(result.Buffer).Trim();

                            if (msg == "POCKETLOG_DISCOVER_REQ")
                            {
                                string reply = $"POCKETLOG_DISCOVER_RES|8888|{Environment.MachineName}";
                                byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                                await udpDiscoveryServer.SendAsync(replyBytes, replyBytes.Length, result.RemoteEndPoint);
                                Log($"📡 Đã phản hồi dò Server LAN (UDP {DiscoveryUdpPort}) cho {result.RemoteEndPoint}");
                            }
                        }
                        catch
                        {
                            if (!isRunning) break;
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                Log($"⚠ Không thể mở cổng UDP {DiscoveryUdpPort}: " + ex.Message);
            }
        }

        private void StopUdpDiscoveryServer()
        {
            try { udpDiscoveryServer?.Close(); } catch { }
            udpDiscoveryServer = null;
        }

        private void StopTcpServer()
        {
            if (!isRunning) return;
            isRunning = false;

            StopUdpDiscoveryServer();

            try { tcpListener?.Stop(); } catch { }
            tcpListener = null;

            foreach (var st in clientStreams.Values.ToList())
            {
                try { st.Dispose(); } catch { }
            }
            clientStreams.Clear();

            foreach (var client in connectedClients.Keys.ToList())
            {
                try { client.Close(); } catch { }
            }
            connectedClients.Clear();
            clientSendLocks.Clear();
            try { serverCertificate?.Dispose(); } catch { }
            serverCertificate = null;

            if (!IsDisposed)
            {
                RefreshOnlineListUI();
                lblStatus.Text = "● SERVER ĐÃ TẠM DỪNG";
                lblStatus.ForeColor = Color.FromArgb(231, 76, 60);
                btnToggleServer.Text = "▶ Bật lại Server";
                btnToggleServer.BackColor = Color.FromArgb(29, 99, 76);
                Log("⏹ Đã dừng TCP Server và đóng các kết nối hiện tại.");
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            string remoteEp = "Unknown";
            try { remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "Unknown"; } catch { }

            SslStream? sslStream = null;
            try
            {
                if (serverCertificate == null)
                    throw new InvalidOperationException("Chưa khởi tạo chứng chỉ TLS trên máy chủ.");

                sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                using (var hsCts = new CancellationTokenSource(8000))
                {
                    await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = serverCertificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = TlsHelper.SupportedTlsProtocols,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                    }, hsCts.Token);
                }

                clientStreams[client] = sslStream;
                while (client.Connected && isRunning)
                {
                    TcpPacket? packet = await TcpPacketHelper.ReadPacketAsync(sslStream);
                    if (packet == null) break;

                    await ProcessPacketAsync(client, sslStream, packet);
                }
            }
            catch (Exception ex)
            {
                if (isRunning)
                {
                    Log($"⚠ Ngắt kết nối từ {remoteEp}: {ex.Message}");
                }
            }
            finally
            {
                connectedClients.TryRemove(client, out _);
                clientStreams.TryRemove(client, out _);
                if (clientSendLocks.TryRemove(client, out var sem))
                {
                    try { sem.Dispose(); } catch { }
                }
                try { sslStream?.Dispose(); } catch { }
                try { client.Close(); } catch { }

                if (isRunning && !IsDisposed)
                {
                    RefreshOnlineListUI();
                    await BroadcastRefreshToAllClientsAsync();
                }
            }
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
            catch
            {
            }
            finally
            {
                sendLock.Release();
            }
        }

        private async Task SendToUsersSafeAsync(TcpPacket packet, params int[] userIds)
        {
            if (userIds == null || userIds.Length == 0) return;
            var targets = new HashSet<int>(userIds);
            var tasks = connectedClients
                .Where(kv => kv.Value > 0 && targets.Contains(kv.Value))
                .Select(kv => SendToClientSafeAsync(kv.Key, packet))
                .ToList();
            if (tasks.Count > 0) await Task.WhenAll(tasks);
        }

        private async Task BroadcastRefreshToAllClientsAsync()
        {
            var refreshPacket = TcpPacket.Create(PacketType.REFRESH_BROADCAST, "SYNC");
            foreach (var kv in connectedClients.Keys.ToList())
            {
                await SendToClientSafeAsync(kv, refreshPacket);
            }
        }
    }
}