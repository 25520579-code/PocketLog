using System.Security.Cryptography;
using System.Text;
using PocketLog.Shared;

namespace PocketLog.Server.Linux
{
    public interface IPocketLogStore
    {
        string BackendDescription { get; }
        void EnsureDatabaseSetup();
        LoginResponseDto HandleLogin(LoginRequestDto? req);
        SyncDataResponseDto BuildSyncDataForUser(int userId, HashSet<int> onlineUserIds);
        void SaveNewPost(PostDto dto);
        AddFriendResponseDto AddFriend(AddFriendRequestDto? req);
        AddFriendResponseDto RemoveFriend(AddFriendRequestDto? req);
        void SaveProofImage(UploadProofRequestDto req);
        void VerifySplitBill(VerifyBillRequestDto req);
        void UpdateUserBudget(UpdateBudgetRequestDto req);
        void UpdateCategoryBudget(UpdateCategoryBudgetRequestDto? req);
        AddFriendResponseDto RespondFriendRequest(RespondFriendRequestDto? req);
        bool TogglePostLike(ToggleLikeRequestDto? req);
        ChatMessageDto? SaveChatMessage(SendChatRequestDto? req);
        void MarkChatRead(MarkChatReadRequestDto? req);
        UpdateProfileResponseDto UpdateUserProfile(UpdateProfileRequestDto? req);
        bool DeletePost(DeletePostRequestDto? req);
        void ResetUserExpenses(ResetExpenseRequestDto? req);
    }

    public static class ServerCommon
    {
        private static readonly TimeZoneInfo VietnamTz = ResolveVietnamTimeZone();

        // Bounded Base64 image cache to eliminate redundant disk reads during multi-client SYNC broadcasts
        private const int MaxCachedImages = 100;
        private const int MaxCachedChars = 32 * 1024 * 1024;
        private static readonly object ImageCacheLock = new();
        private static readonly Dictionary<string, (string Base64, LinkedListNode<string> Node)> ImageCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> ImageLru = new();
        private static long totalCachedChars;

        private static TimeZoneInfo ResolveVietnamTimeZone()
        {
            foreach (string id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
            }
            return TimeZoneInfo.CreateCustomTimeZone("ICT", TimeSpan.FromHours(7), "Vietnam Time", "Vietnam Time");
        }

        public static DateTime NowVn() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTz);

        public static string HashPassword(string? password) => PasswordSecurity.HashPassword(password);

        public static bool VerifyPassword(string? inputPassword, string? storedHash) =>
            PasswordSecurity.VerifyPassword(inputPassword, storedHash, out _);

        public static bool VerifyPassword(string? inputPassword, string? storedHash, out bool needsRehash) =>
            PasswordSecurity.VerifyPassword(inputPassword, storedHash, out needsRehash);

        public static string SaveBase64ToImageFile(string storageFolder, string? base64, string prefix, int maxDecodedBytes = 8 * 1024 * 1024)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                if (bytes.Length == 0 || bytes.Length > maxDecodedBytes) return "";
                Directory.CreateDirectory(storageFolder);
                string fileName = $"{prefix}_{Guid.NewGuid():N}.jpg";
                string fullPath = Path.Combine(storageFolder, fileName);
                File.WriteAllBytes(fullPath, bytes);
                PutCachedImage(fullPath, base64);
                return fileName;
            }
            catch
            {
                return "";
            }
        }

        public static string ReadImageFileAsBase64(string storageFolder, string? fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            try
            {
                string safeName = Path.GetFileName(fileName);
                if (string.IsNullOrEmpty(safeName)) return "";
                string fullPath = Path.Combine(storageFolder, safeName);

                lock (ImageCacheLock)
                {
                    if (ImageCache.TryGetValue(fullPath, out var entry))
                    {
                        ImageLru.Remove(entry.Node);
                        ImageLru.AddFirst(entry.Node);
                        return entry.Base64;
                    }
                }

                if (!File.Exists(fullPath)) return "";
                string encoded = Convert.ToBase64String(File.ReadAllBytes(fullPath));
                PutCachedImage(fullPath, encoded);
                return encoded;
            }
            catch
            {
                return "";
            }
        }

        public static void DeleteImageFileIfExists(string storageFolder, string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            try
            {
                string safeName = Path.GetFileName(fileName);
                if (string.IsNullOrEmpty(safeName)) return;
                string fullPath = Path.Combine(storageFolder, safeName);
                EvictCachedImage(fullPath);
                if (File.Exists(fullPath)) File.Delete(fullPath);
            }
            catch { }
        }

        private static void PutCachedImage(string fullPath, string base64)
        {
            if (string.IsNullOrEmpty(base64) || base64.Length > 8 * 1024 * 1024) return;
            lock (ImageCacheLock)
            {
                if (ImageCache.TryGetValue(fullPath, out var existing))
                {
                    totalCachedChars -= existing.Base64.Length;
                    ImageLru.Remove(existing.Node);
                    ImageCache.Remove(fullPath);
                }

                var node = new LinkedListNode<string>(fullPath);
                ImageLru.AddFirst(node);
                ImageCache[fullPath] = (base64, node);
                totalCachedChars += base64.Length;

                while ((ImageCache.Count > MaxCachedImages || totalCachedChars > MaxCachedChars) && ImageLru.Last != null)
                {
                    string victimKey = ImageLru.Last.Value;
                    ImageLru.RemoveLast();
                    if (ImageCache.Remove(victimKey, out var victim))
                    {
                        totalCachedChars -= victim.Base64.Length;
                    }
                }
            }
        }

        private static void EvictCachedImage(string fullPath)
        {
            lock (ImageCacheLock)
            {
                if (ImageCache.Remove(fullPath, out var existing))
                {
                    totalCachedChars -= existing.Base64.Length;
                    ImageLru.Remove(existing.Node);
                }
            }
        }
    }
}
