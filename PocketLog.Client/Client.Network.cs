using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Sockets;
using System.Threading.Tasks;
using PocketLog.Shared;

namespace PocketLog.Client
{
    public partial class Client
    {
        private readonly object imageKeySnapshotLock = new object();
        private readonly HashSet<string> knownPostImageKeys = new HashSet<string>();
        private readonly HashSet<string> knownProofImageKeys = new HashSet<string>();
        private readonly HashSet<string> knownAvatarImageKeys = new HashSet<string>();
        private async Task SendPacketSafeAsync(TcpPacket packet)
        {
            Stream activeStream = netStream;
            if (!isConnected || activeStream == null) return;
            await sendLock.WaitAsync();
            try
            {
                activeStream = netStream;
                if (isConnected && activeStream != null)
                {
                    await TcpPacketHelper.SendPacketAsync(activeStream, packet);
                }
            }
            catch { }
            finally
            {
                sendLock.Release();
            }
        }

        private async Task ListenFromServerLoopAsync()
        {
            bool unexpectedDisconnect = false;
            try
            {
                while (isConnected && netStream != null && tcpClient != null && tcpClient.Connected)
                {
                    Stream activeStream = netStream;
                    if (activeStream == null) break;
                    TcpPacket? packet = await TcpPacketHelper.ReadPacketAsync(activeStream);
                    if (packet == null)
                    {
                        unexpectedDisconnect = isConnected && currentUserId > 0;
                        break;
                    }

                    switch (packet.Type)
                    {
                        case PacketType.LOGIN_RES:
                            {
                                var res = packet.GetPayload<LoginResponseDto>();
                                if (res != null && res.Success)
                                {
                                    onAuthFailedUI = null;
                                    currentUserId = res.UserId;
                                    currentUsername = res.Username;
                                    currentFullName = res.FullName;
                                    currentAvatarBase64 = res.AvatarBase64 ?? "";
                                    totalBudgetLimit = ResolveSyncedMonthlyBudget(res.MonthlyBudget, categorySum: null);
                                    InitializeDefaultBudgets();

                                    Bitmap loginAvt = !string.IsNullOrEmpty(currentAvatarBase64)
                                        ? DecodeBase64Bitmap(currentAvatarBase64)
                                        : null;

                                    BeginInvoke(new Action(() =>
                                    {
                                        string key = ComputeImageCacheKey(currentUserId, currentAvatarBase64);
                                        if (key != null && loginAvt != null)
                                        {
                                            avatarImageCache[key] = loginAvt;
                                            currentAvatarImage = loginAvt;
                                            lock (imageKeySnapshotLock) knownAvatarImageKeys.Add(key);
                                        }
                                        else
                                        {
                                            loginAvt?.Dispose();
                                            currentAvatarImage = null;
                                        }

                                        UpdateHeaderUserUI(currentFullName);
                                        pnlBottomNav.Visible = true;
                                        OpenInitialAuthenticatedTab("FEED");
                                    }));

                                    await SendPacketSafeAsync(TcpPacket.Create(PacketType.SYNC_REQ, currentUserId));
                                }
                                else
                                {
                                    string errMsg = res?.Message ?? "Đăng nhập thất bại!";
                                    CloseCurrentSocket();
                                    BeginInvoke(new Action(() => onAuthFailedUI?.Invoke(errMsg)));
                                    return;
                                }
                                break;
                            }

                        case PacketType.ADD_FRIEND_RES:
                            {
                                var res = packet.GetPayload<AddFriendResponseDto>();
                                if (res != null)
                                {
                                    BeginInvoke(new Action(() =>
                                    {
                                        friendDrawerFeedback = res.Message;
                                        friendDrawerFeedbackSuccess = res.Success;
                                        if (pnlDrawerBackdrop.Visible)
                                        {
                                            RenderFriendsDrawerContent("");
                                        }
                                    }));
                                }
                                break;
                            }

                        case PacketType.SYNC_RES:
                            {
                                var syncData = packet.GetPayload<SyncDataResponseDto>();
                                if (syncData != null)
                                {
                                    var (prePosts, preProofs, preAvatars) = await Task.Run(() => PreDecodeUncachedSyncImages(syncData));
                                    if (!IsDisposed && IsHandleCreated)
                                    {
                                        BeginInvoke(new Action(() => ApplySyncedDataInternal(syncData, prePosts, preProofs, preAvatars)));
                                    }
                                    else
                                    {
                                        DisposeUnusedImageMap(prePosts);
                                        DisposeUnusedImageMap(preProofs);
                                        DisposeUnusedImageMap(preAvatars);
                                    }
                                }
                                break;
                            }

                        case PacketType.UPDATE_PROFILE_RES:
                            {
                                var res = packet.GetPayload<UpdateProfileResponseDto>();
                                if (res != null)
                                {
                                    Bitmap preDecodedAvt = res.Success && !string.IsNullOrEmpty(res.AvatarBase64)
                                        ? DecodeBase64Bitmap(res.AvatarBase64)
                                        : null;

                                    if (!IsDisposed && IsHandleCreated)
                                    {
                                        BeginInvoke(new Action(() =>
                                        {
                                            try
                                            {
                                                if (res.Success)
                                                {
                                                    currentUsername = res.Username ?? currentUsername;
                                                    currentFullName = res.FullName ?? currentFullName;
                                                    currentAvatarBase64 = res.AvatarBase64 ?? "";

                                                    string avtKey = ComputeImageCacheKey(currentUserId, currentAvatarBase64);
                                                    if (avtKey != null)
                                                    {
                                                        if (!avatarImageCache.TryGetValue(avtKey, out Image cached) && preDecodedAvt != null)
                                                        {
                                                            avatarImageCache[avtKey] = preDecodedAvt;
                                                            cached = preDecodedAvt;
                                                            preDecodedAvt = null;
                                                        }
                                                        else
                                                        {
                                                            preDecodedAvt?.Dispose();
                                                            preDecodedAvt = null;
                                                        }
                                                        currentAvatarImage = cached;
                                                        lock (imageKeySnapshotLock) knownAvatarImageKeys.Add(avtKey);
                                                    }
                                                    else
                                                    {
                                                        preDecodedAvt?.Dispose();
                                                        preDecodedAvt = null;
                                                        currentAvatarImage = null;
                                                    }

                                                    UpdateHeaderUserUI(currentFullName);
                                                    RefreshDataDrivenPanesOnSync();
                                                }
                                                else
                                                {
                                                    preDecodedAvt?.Dispose();
                                                }
                                            }
                                            finally
                                            {
                                                pendingProfileUpdateTcs?.TrySetResult(res);
                                            }
                                        }));
                                    }
                                    else
                                    {
                                        preDecodedAvt?.Dispose();
                                        pendingProfileUpdateTcs?.TrySetResult(res);
                                    }
                                }
                                break;
                            }

                        case PacketType.REFRESH_BROADCAST:
                            {
                                if (currentUserId > 0)
                                {
                                    await SendPacketSafeAsync(TcpPacket.Create(PacketType.SYNC_REQ, currentUserId));
                                }
                                break;
                            }

                        case PacketType.CHAT_MESSAGE_PUSH:
                            {
                                var msg = packet.GetPayload<ChatMessageDto>();
                                if (msg != null)
                                    BeginInvoke(new Action(() => OnChatMessageReceived(msg)));
                                break;
                            }
                    }
                }
            }
            catch
            {
                unexpectedDisconnect = isConnected && currentUserId > 0;
            }

            bool authInterrupted = isConnected && currentUserId == 0;
            if (unexpectedDisconnect && !IsDisposed)
            {
                CloseCurrentSocket();
                BeginInvoke(new Action(() =>
                {
                    DisposeCachedImages();
                    currentUserId = 0;
                    currentUsername = "";
                    currentFullName = "";
                    currentAvatarBase64 = "";
                    currentAvatarImage = null;
                    ShowAuthScreen("Mất kết nối tới Server! Vui lòng kết nối lại.");
                }));
            }
            else if (authInterrupted && !IsDisposed)
            {
                CloseCurrentSocket();
                BeginInvoke(new Action(() => onAuthFailedUI?.Invoke("Server đã ngắt kết nối trong lúc đăng nhập!")));
            }
        }

        private static string ComputeImageCacheKey(int itemId, string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            int len = base64.Length;
            int headLen = Math.Min(16, len);
            string head = base64.Substring(0, headLen);
            string tail = len > 16 ? base64.Substring(len - 16, 16) : head;
            return $"{itemId}:{len}:{head}:{tail}";
        }

        private (Dictionary<string, Image> Posts, Dictionary<string, Image> Proofs, Dictionary<string, Image> Avatars) PreDecodeUncachedSyncImages(SyncDataResponseDto data)
        {
            var prePosts = new Dictionary<string, Image>();
            var preProofs = new Dictionary<string, Image>();
            var preAvatars = new Dictionary<string, Image>();
            HashSet<string> postSnapshot;
            HashSet<string> proofSnapshot;
            HashSet<string> avatarSnapshot;
            lock (imageKeySnapshotLock)
            {
                postSnapshot = new HashSet<string>(knownPostImageKeys);
                proofSnapshot = new HashSet<string>(knownProofImageKeys);
                avatarSnapshot = new HashSet<string>(knownAvatarImageKeys);
            }

            void PreDecodeAvatar(int uid, string b64)
            {
                if (uid <= 0 || string.IsNullOrEmpty(b64)) return;
                string key = ComputeImageCacheKey(uid, b64);
                if (key != null && !avatarSnapshot.Contains(key) && !preAvatars.ContainsKey(key))
                {
                    Bitmap bmp = DecodeBase64Bitmap(b64);
                    if (bmp != null) preAvatars[key] = bmp;
                }
            }

            PreDecodeAvatar(currentUserId, data.MyAvatarBase64);
            if (data.MyFriends != null)
                foreach (var f in data.MyFriends) PreDecodeAvatar(f.UserId, f.AvatarBase64);
            if (data.SuggestedUsers != null)
                foreach (var s in data.SuggestedUsers) PreDecodeAvatar(s.UserId, s.AvatarBase64);
            if (data.IncomingFriendRequests != null)
                foreach (var req in data.IncomingFriendRequests) PreDecodeAvatar(req.RequesterId, req.AvatarBase64);

            if (data.Posts != null)
            {
                foreach (var p in data.Posts)
                {
                    PreDecodeAvatar(p.AuthorId, p.AuthorAvatarBase64);
                    string key = ComputeImageCacheKey(p.PostId, p.ImageBase64);
                    if (key != null && !postSnapshot.Contains(key) && !prePosts.ContainsKey(key))
                    {
                        Bitmap bmp = DecodeBase64Bitmap(p.ImageBase64);
                        if (bmp != null) prePosts[key] = bmp;
                    }
                }
            }

            if (data.SplitBills != null)
            {
                foreach (var b in data.SplitBills)
                {
                    string key = ComputeImageCacheKey(b.SplitId, b.ProofImageBase64);
                    if (key != null && !proofSnapshot.Contains(key) && !preProofs.ContainsKey(key))
                    {
                        Bitmap bmp = DecodeBase64Bitmap(b.ProofImageBase64);
                        if (bmp != null) preProofs[key] = bmp;
                    }
                }
            }

            return (prePosts, preProofs, preAvatars);
        }

        private static void DisposeUnusedImageMap(Dictionary<string, Image> map)
        {
            if (map == null || map.Count == 0) return;
            foreach (var img in map.Values)
            {
                try { img?.Dispose(); } catch { }
            }
            map.Clear();
        }

        private static void PruneImageCache(Dictionary<string, Image> cache, HashSet<string> keepKeys)
        {
            List<string> staleKeys = null;
            foreach (string key in cache.Keys)
            {
                if (!keepKeys.Contains(key))
                {
                    staleKeys ??= new List<string>();
                    staleKeys.Add(key);
                }
            }
            if (staleKeys == null) return;

            foreach (string key in staleKeys)
            {
                if (cache.TryGetValue(key, out Image staleImg))
                {
                    cache.Remove(key);
                    try { staleImg?.Dispose(); } catch { }
                }
            }
        }

        private void ApplySyncedDataToUI(SyncDataResponseDto data) => ApplySyncedDataInternal(data, null, null, null);

        private Image ResolveCachedAvatar(
            int uid,
            string base64,
            Dictionary<string, Image> preDecodedAvatars,
            HashSet<string> activeAvatarKeys)
        {
            if (uid <= 0 || string.IsNullOrEmpty(base64)) return null;
            string key = ComputeImageCacheKey(uid, base64);
            if (key == null) return null;

            activeAvatarKeys.Add(key);
            if (!avatarImageCache.TryGetValue(key, out Image avtImg))
            {
                if (preDecodedAvatars != null && preDecodedAvatars.TryGetValue(key, out Image preImg))
                {
                    avtImg = preImg;
                    preDecodedAvatars.Remove(key);
                }
                else
                {
                    avtImg = DecodeBase64Bitmap(base64);
                }
                if (avtImg != null) avatarImageCache[key] = avtImg;
            }
            return avtImg;
        }

        private void ApplySyncedDataInternal(
            SyncDataResponseDto data,
            Dictionary<string, Image> preDecodedPosts,
            Dictionary<string, Image> preDecodedProofs,
            Dictionary<string, Image> preDecodedAvatars)
        {
            var activeAvatarKeys = new HashSet<string>();

            if (!string.IsNullOrWhiteSpace(data.MyFullName) || !string.IsNullOrWhiteSpace(data.MyUsername))
            {
                string nextName = string.IsNullOrWhiteSpace(data.MyFullName) ? currentFullName : data.MyFullName.Trim();
                string nextUsername = string.IsNullOrWhiteSpace(data.MyUsername) ? currentUsername : data.MyUsername.Trim();
                string nextAvtB64 = data.MyAvatarBase64 ?? "";
                Image nextAvtImg = ResolveCachedAvatar(currentUserId, nextAvtB64, preDecodedAvatars, activeAvatarKeys);

                bool headerChanged = !string.Equals(currentFullName, nextName, StringComparison.Ordinal) ||
                                     !string.Equals(currentUsername, nextUsername, StringComparison.Ordinal) ||
                                     !ReferenceEquals(currentAvatarImage, nextAvtImg);
                currentFullName = nextName;
                currentUsername = nextUsername;
                currentAvatarBase64 = nextAvtB64;
                currentAvatarImage = nextAvtImg;

                if (headerChanged && IsHandleCreated && !IsDisposed)
                    UpdateHeaderUserUI(currentFullName);
            }

            currentMonthLabel = string.IsNullOrWhiteSpace(data.CurrentMonthLabel)
                ? $"Tháng {DateTime.Now.Month}/{DateTime.Now.Year}"
                : data.CurrentMonthLabel.Trim();
            currentExpenseResetAt = data.ExpenseResetAt ?? "";

            InitializeDefaultBudgets();
            long syncedCategorySum = 0;
            if (data.CategoryBudgets != null)
            {
                foreach (var kv in data.CategoryBudgets)
                {
                    if (kv.Value > 0)
                    {
                        categoryBudgets[kv.Key] = kv.Value;
                        syncedCategorySum += kv.Value;
                    }
                }
            }
            totalBudgetLimit = ResolveSyncedMonthlyBudget(data.MonthlyBudget, (int)Math.Min(int.MaxValue, syncedCategorySum));

            myFriends.Clear();
            foreach (var f in data.MyFriends)
            {
                myFriends.Add(new FriendUser
                {
                    UserId = f.UserId,
                    Name = f.FullName,
                    Handle = f.Username,
                    IsOnline = f.IsOnline,
                    FriendStatus = f.FriendStatus,
                    AvatarBase64 = f.AvatarBase64 ?? "",
                    AvatarImage = ResolveCachedAvatar(f.UserId, f.AvatarBase64, preDecodedAvatars, activeAvatarKeys)
                });
            }

            friendSuggestions.Clear();
            foreach (var s in data.SuggestedUsers)
            {
                friendSuggestions.Add(new FriendUser
                {
                    UserId = s.UserId,
                    Name = s.FullName,
                    Handle = s.Username,
                    IsOnline = s.IsOnline,
                    FriendStatus = s.FriendStatus,
                    AvatarBase64 = s.AvatarBase64 ?? "",
                    AvatarImage = ResolveCachedAvatar(s.UserId, s.AvatarBase64, preDecodedAvatars, activeAvatarKeys)
                });
            }

            // Lời mời kết bạn đến
            incomingFriendRequests.Clear();
            foreach (var req in data.IncomingFriendRequests)
            {
                ResolveCachedAvatar(req.RequesterId, req.AvatarBase64, preDecodedAvatars, activeAvatarKeys);
                incomingFriendRequests.Add(req);
            }

            // Tin nhắn từ server
            chatMessages.Clear();
            foreach (var msg in data.Messages)
                chatMessages.Add(msg);

            posts.Clear();
            taggedDebts.Clear();

            var activePostKeys = new HashSet<string>();
            foreach (var p in data.Posts)
            {
                string key = ComputeImageCacheKey(p.PostId, p.ImageBase64);
                Image postImg = null;
                if (key != null)
                {
                    activePostKeys.Add(key);
                    if (!postImageCache.TryGetValue(key, out postImg))
                    {
                        if (preDecodedPosts != null && preDecodedPosts.TryGetValue(key, out Image preImg))
                        {
                            postImg = preImg;
                            preDecodedPosts.Remove(key);
                        }
                        else
                        {
                            postImg = DecodeBase64Bitmap(p.ImageBase64);
                        }
                        if (postImg != null) postImageCache[key] = postImg;
                    }
                }

                bool mine = (p.AuthorId == currentUserId);
                Image authorAvt = mine
                    ? (currentAvatarImage ?? ResolveCachedAvatar(p.AuthorId, p.AuthorAvatarBase64, preDecodedAvatars, activeAvatarKeys))
                    : ResolveCachedAvatar(p.AuthorId, p.AuthorAvatarBase64, preDecodedAvatars, activeAvatarKeys);
                posts.Add(new LocketPost
                {
                    PostId = p.PostId,
                    IsMine = mine,
                    Author = mine ? $"{p.AuthorName} (Bạn)" : p.AuthorName,
                    HasTag = p.HasTag,
                    TaggedFriends = p.TaggedFriends ?? new List<string>(),
                    Category = p.Category,
                    NoteTop = p.NoteTop,
                    CaptionInside = p.CaptionInside,
                    Amount = p.Amount,
                    Time = p.Time,
                    Emoji = GetCategoryEmoji(p.Category),
                    PhotoBg = GetHarmonizedPostPhotoBg(p, mine),
                    CustomImage = postImg,
                    AuthorAvatarImage = authorAvt,
                    CountsInCurrentCycle = p.CountsInCurrentCycle
                });
            }
            PruneImageCache(postImageCache, activePostKeys);
            DisposeUnusedImageMap(preDecodedPosts);

            var activeProofKeys = new HashSet<string>();
            foreach (var b in data.SplitBills)
            {
                string key = ComputeImageCacheKey(b.SplitId, b.ProofImageBase64);
                Image proofImg = null;
                if (key != null)
                {
                    activeProofKeys.Add(key);
                    if (!proofImageCache.TryGetValue(key, out proofImg))
                    {
                        if (preDecodedProofs != null && preDecodedProofs.TryGetValue(key, out Image preImg))
                        {
                            proofImg = preImg;
                            preDecodedProofs.Remove(key);
                        }
                        else
                        {
                            proofImg = DecodeBase64Bitmap(b.ProofImageBase64);
                        }
                        if (proofImg != null) proofImageCache[key] = proofImg;
                    }
                }

                taggedDebts.Add(new TaggedDebtItem
                {
                    SplitId = b.SplitId,
                    PostId = b.PostId,
                    CreditorId = b.CreditorId,
                    CreditorName = b.CreditorName,
                    DebtorId = b.DebtorId,
                    DebtorName = b.DebtorName,
                    Title = b.Title,
                    Category = b.Category,
                    TotalAmount = b.TotalAmount,
                    MyShare = b.AmountOwed,
                    SplitDetail = b.SplitDetail,
                    Time = b.Time,
                    IsSentProof = b.IsSentProof,
                    IsConfirmedPaid = b.IsPaid,
                    ProofImage = proofImg,
                    StatusNote = b.StatusNote,
                    CountsInCurrentCycle = b.CountsInCurrentCycle
                });
            }
            PruneImageCache(proofImageCache, activeProofKeys);
            DisposeUnusedImageMap(preDecodedProofs);
            PruneImageCache(avatarImageCache, activeAvatarKeys);
            DisposeUnusedImageMap(preDecodedAvatars);

            lock (imageKeySnapshotLock)
            {
                knownPostImageKeys.Clear();
                foreach (string k in activePostKeys) knownPostImageKeys.Add(k);
                knownProofImageKeys.Clear();
                foreach (string k in activeProofKeys) knownProofImageKeys.Add(k);
                knownAvatarImageKeys.Clear();
                foreach (string k in activeAvatarKeys) knownAvatarImageKeys.Add(k);
            }

            RecalcUnreadCount(refreshUiOnChange: false);
            RefreshDataDrivenPanesOnSync();
            UpdateBottomTabIcons();

            if (pnlDrawerBackdrop.Visible)
                RenderFriendsDrawerContent(currentFriendsSearchKeyword);

            RefreshOpenChatOnSync();
        }

        private static readonly Color[] FriendSocialPhotoPalette =
        {
            Color.FromArgb(244, 63, 94),
            Color.FromArgb(245, 158, 11),
            Color.FromArgb(139, 92, 246),
            Color.FromArgb(14, 165, 233),
            Color.FromArgb(16, 185, 129),
            Color.FromArgb(99, 102, 241)
        };

        private static Color GetHarmonizedPostPhotoBg(PostDto post, bool isMine)
        {
            string cat = post?.Category ?? "";
            if (isMine)
            {
                if (cat.Contains("Đồ ăn") || cat.Contains("Ăn uống")) return Color.FromArgb(13, 148, 136);
                if (cat.Contains("Xăng")) return Color.FromArgb(2, 132, 199);
                if (cat.Contains("Quần áo")) return Color.FromArgb(124, 58, 237);
                if (cat.Contains("Tiền trọ")) return Color.FromArgb(79, 70, 229);
                if (cat.Contains("Mua sắm")) return Color.FromArgb(219, 39, 119);
                if (cat.Contains("Học tập")) return Color.FromArgb(14, 165, 233);
                return ((post?.PostId ?? 0) % 2 == 0)
                    ? Color.FromArgb(79, 70, 229)
                    : Color.FromArgb(13, 148, 136);
            }

            if (cat.Contains("Đồ ăn") || cat.Contains("Ăn uống")) return Color.FromArgb(244, 63, 94);
            if (cat.Contains("Xăng")) return Color.FromArgb(245, 158, 11);
            if (cat.Contains("Quần áo")) return Color.FromArgb(168, 85, 247);
            if (cat.Contains("Tiền trọ")) return Color.FromArgb(99, 102, 241);
            if (cat.Contains("Mua sắm")) return Color.FromArgb(236, 72, 153);
            if (cat.Contains("Học tập")) return Color.FromArgb(14, 165, 233);

            uint idx = unchecked((uint)((post?.AuthorId ?? 0) + (post?.PostId ?? 0))) % (uint)FriendSocialPhotoPalette.Length;
            return FriendSocialPhotoPalette[idx];
        }

        private static readonly object MonthlyBudgetPrefsLock = new object();

        private static string GetMonthlyBudgetPrefsPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketLog");
            return Path.Combine(dir, "monthly_budget_prefs.txt");
        }

        private string GetMonthlyBudgetPrefsKey()
        {
            string host = string.IsNullOrWhiteSpace(currentServerIp) ? "127.0.0.1" : currentServerIp.Trim().ToLowerInvariant();
            return $"{host}:{currentServerPort}:{currentUserId}";
        }

        private static Dictionary<string, (int ManualBudget, int LastServerBudget)> ReadMonthlyBudgetPrefsMap()
        {
            var map = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = GetMonthlyBudgetPrefsPath();
                if (!File.Exists(path)) return map;
                foreach (string line in File.ReadAllLines(path))
                {
                    string[] parts = line.Split('|');
                    if (parts.Length >= 3 &&
                        !string.IsNullOrWhiteSpace(parts[0]) &&
                        int.TryParse(parts[1], out int manualVal) &&
                        int.TryParse(parts[2], out int lastSrvVal))
                    {
                        map[parts[0].Trim()] = (Math.Max(0, manualVal), lastSrvVal);
                    }
                }
            }
            catch { }
            return map;
        }

        private static void WriteMonthlyBudgetPrefsMap(Dictionary<string, (int ManualBudget, int LastServerBudget)> map)
        {
            try
            {
                string path = GetMonthlyBudgetPrefsPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var lines = new List<string>(map.Count);
                foreach (var kv in map)
                {
                    lines.Add($"{kv.Key}|{kv.Value.ManualBudget}|{kv.Value.LastServerBudget}");
                }
                File.WriteAllLines(path, lines);
            }
            catch { }
        }

        private void SaveManualMonthlyBudgetOverride(int manualBudget)
        {
            if (currentUserId <= 0) return;
            lock (MonthlyBudgetPrefsLock)
            {
                var map = ReadMonthlyBudgetPrefsMap();
                string key = GetMonthlyBudgetPrefsKey();
                int lastSrv = map.TryGetValue(key, out var existing) ? existing.LastServerBudget : -1;
                map[key] = (Math.Max(0, manualBudget), lastSrv);
                WriteMonthlyBudgetPrefsMap(map);
            }
        }

        private void EnsureManualMonthlyBudgetPinned(int currentBudget)
        {
            if (currentUserId <= 0) return;
            lock (MonthlyBudgetPrefsLock)
            {
                var map = ReadMonthlyBudgetPrefsMap();
                string key = GetMonthlyBudgetPrefsKey();
                if (!map.ContainsKey(key))
                {
                    map[key] = (Math.Max(0, currentBudget), -1);
                    WriteMonthlyBudgetPrefsMap(map);
                }
            }
        }

        private int ResolveSyncedMonthlyBudget(int serverMonthlyBudget, int? categorySum)
        {
            int safeServer = Math.Max(0, serverMonthlyBudget);
            if (currentUserId <= 0) return safeServer;

            lock (MonthlyBudgetPrefsLock)
            {
                var map = ReadMonthlyBudgetPrefsMap();
                string key = GetMonthlyBudgetPrefsKey();
                if (!map.TryGetValue(key, out var pref))
                {
                    return safeServer;
                }

                if (!categorySum.HasValue)
                {
                    return pref.ManualBudget;
                }

                if (safeServer == pref.ManualBudget)
                {
                    if (pref.LastServerBudget != safeServer)
                    {
                        map[key] = (pref.ManualBudget, safeServer);
                        WriteMonthlyBudgetPrefsMap(map);
                    }
                    return pref.ManualBudget;
                }

                // Old/un-updated servers overwrite MonthlyBudget with sum of CategoryBudgets on sync.
                if (safeServer == categorySum.Value && pref.ManualBudget != categorySum.Value)
                {
                    if (pref.LastServerBudget != safeServer)
                    {
                        map[key] = (pref.ManualBudget, safeServer);
                        WriteMonthlyBudgetPrefsMap(map);
                    }
                    return pref.ManualBudget;
                }

                if (pref.LastServerBudget >= 0 && safeServer != pref.LastServerBudget)
                {
                    map[key] = (safeServer, safeServer);
                    WriteMonthlyBudgetPrefsMap(map);
                    return safeServer;
                }

                if (pref.LastServerBudget != safeServer)
                {
                    map[key] = (pref.ManualBudget, safeServer);
                    WriteMonthlyBudgetPrefsMap(map);
                }
                return pref.ManualBudget;
            }
        }

        private void CloseCurrentSocket()
        {
            isConnected = false;
            pendingProfileUpdateTcs?.TrySetResult(new UpdateProfileResponseDto
            {
                Success = false,
                Message = "Mất kết nối tới Server!"
            });
            try { netStream?.Close(); } catch { }
            try { tcpClient?.Close(); } catch { }
            netStream = null;
            tcpClient = null;
        }
    }
}