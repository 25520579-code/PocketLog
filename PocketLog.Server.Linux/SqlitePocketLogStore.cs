using Microsoft.Data.Sqlite;
using PocketLog.Shared;

namespace PocketLog.Server.Linux
{
    /// <summary>
    /// Kho dữ liệu SQLite tự động tích hợp sẵn (tốn ~35MB RAM, không cần cài đặt Database ngoài).
    /// Giúp Server chạy mượt trên mọi máy ảo Linux miễn phí (Azure B1s 1GB, Oracle Free, Codespaces, Docker).
    /// </summary>
    public sealed class SqlitePocketLogStore : IPocketLogStore
    {
        private readonly string dbFilePath;
        private readonly string connStr;
        private readonly string storageFolder;
        private readonly object writeLock = new object();

        public string BackendDescription => $"SQLite ({dbFilePath})";

        public SqlitePocketLogStore(string dataDirectory, string storageFolder)
        {
            Directory.CreateDirectory(dataDirectory);
            Directory.CreateDirectory(storageFolder);
            this.dbFilePath = Path.Combine(dataDirectory, "PocketLogDB.sqlite");
            this.storageFolder = storageFolder;
            this.connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbFilePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared,
                DefaultTimeout = 10
            }.ToString();
        }

        private SqliteConnection OpenConnection()
        {
            var conn = new SqliteConnection(connStr);
            conn.Open();
            // Hỗ trợ so sánh chữ thường đầy đủ dấu tiếng Việt (Đ/đ, Ă/ă, Ê/ê...) giống SQL Server NVARCHAR
            conn.CreateFunction("VN_LOWER", (string? s) => (s ?? "").ToLowerInvariant());
            using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA temp_store = MEMORY;";
            pragma.ExecuteNonQuery();
            return conn;
        }

        public void EnsureDatabaseSetup()
        {
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var walCmd = conn.CreateCommand();
                walCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA cache_size = -8000;";
                walCmd.ExecuteNonQuery();

                string schemaSql = @"
CREATE TABLE IF NOT EXISTS Users (
    UserID INTEGER PRIMARY KEY AUTOINCREMENT,
    Username TEXT NOT NULL UNIQUE,
    PasswordHash TEXT NOT NULL,
    FullName TEXT NOT NULL,
    MonthlyBudget INTEGER DEFAULT 0,
    AvatarPath TEXT NULL
);
CREATE TABLE IF NOT EXISTS Friendships (
    FriendshipID INTEGER PRIMARY KEY AUTOINCREMENT,
    RequesterID INTEGER NOT NULL REFERENCES Users(UserID),
    AddresseeID INTEGER NOT NULL REFERENCES Users(UserID),
    Status TEXT DEFAULT 'Accepted',
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS ExpenseGroups (
    GroupID INTEGER PRIMARY KEY AUTOINCREMENT,
    CreatedBy INTEGER NOT NULL REFERENCES Users(UserID),
    GroupName TEXT NOT NULL,
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS GroupMembers (
    GroupID INTEGER NOT NULL REFERENCES ExpenseGroups(GroupID),
    UserID INTEGER NOT NULL REFERENCES Users(UserID),
    JoinedAt TEXT NOT NULL,
    PRIMARY KEY (GroupID, UserID)
);
CREATE TABLE IF NOT EXISTS ExpensePosts (
    PostID INTEGER PRIMARY KEY AUTOINCREMENT,
    UserID INTEGER NOT NULL REFERENCES Users(UserID),
    GroupID INTEGER NULL REFERENCES ExpenseGroups(GroupID),
    ImagePath TEXT NOT NULL,
    Caption TEXT,
    IsPublicToFriends INTEGER DEFAULT 1,
    IsExpenseTracked INTEGER DEFAULT 1,
    TotalAmount INTEGER DEFAULT 0,
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS ExpenseItems (
    ItemID INTEGER PRIMARY KEY AUTOINCREMENT,
    PostID INTEGER NOT NULL REFERENCES ExpensePosts(PostID),
    ItemName TEXT NOT NULL,
    Amount INTEGER NOT NULL,
    Category TEXT NOT NULL,
    PosX REAL DEFAULT 0.5,
    PosY REAL DEFAULT 0.5
);
CREATE TABLE IF NOT EXISTS SplitBills (
    SplitID INTEGER PRIMARY KEY AUTOINCREMENT,
    PostID INTEGER NOT NULL REFERENCES ExpensePosts(PostID),
    DebtorID INTEGER NOT NULL REFERENCES Users(UserID),
    AmountOwed INTEGER NOT NULL,
    IsPaid INTEGER DEFAULT 0,
    ProofImagePath TEXT NULL,
    StatusNote TEXT DEFAULT 'Chưa đính kèm ảnh chuyển khoản',
    PaidAt TEXT NULL,
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS UserCategoryBudgets (
    UserID INTEGER NOT NULL REFERENCES Users(UserID),
    Category TEXT NOT NULL,
    BudgetLimit INTEGER NOT NULL,
    PRIMARY KEY (UserID, Category)
);
CREATE TABLE IF NOT EXISTS PostLikes (
    PostID INTEGER NOT NULL REFERENCES ExpensePosts(PostID),
    UserID INTEGER NOT NULL REFERENCES Users(UserID),
    CreatedAt TEXT NOT NULL,
    PRIMARY KEY (PostID, UserID)
);
CREATE TABLE IF NOT EXISTS DirectMessages (
    MessageID INTEGER PRIMARY KEY AUTOINCREMENT,
    SenderID INTEGER NOT NULL REFERENCES Users(UserID),
    ReceiverID INTEGER NOT NULL REFERENCES Users(UserID),
    Content TEXT NOT NULL,
    IsRead INTEGER DEFAULT 0,
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS PostTags (
    PostID INTEGER NOT NULL REFERENCES ExpensePosts(PostID),
    UserID INTEGER NOT NULL REFERENCES Users(UserID),
    PRIMARY KEY (PostID, UserID)
);";
                using var cmd = conn.CreateCommand();
                cmd.CommandText = schemaSql;
                cmd.ExecuteNonQuery();

                bool hasAvatarPath = false;
                bool hasExpenseResetAt = false;
                using (var colCmd = conn.CreateCommand())
                {
                    colCmd.CommandText = "PRAGMA table_info(Users);";
                    using var r = colCmd.ExecuteReader();
                    while (r.Read())
                    {
                        string colName = r["name"]?.ToString() ?? "";
                        if (string.Equals(colName, "AvatarPath", StringComparison.OrdinalIgnoreCase))
                            hasAvatarPath = true;
                        else if (string.Equals(colName, "ExpenseResetAt", StringComparison.OrdinalIgnoreCase))
                            hasExpenseResetAt = true;
                    }
                }
                if (!hasAvatarPath)
                {
                    using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = "ALTER TABLE Users ADD COLUMN AvatarPath TEXT NULL;";
                    alterCmd.ExecuteNonQuery();
                }
                if (!hasExpenseResetAt)
                {
                    using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = "ALTER TABLE Users ADD COLUMN ExpenseResetAt TEXT NULL;";
                    alterCmd.ExecuteNonQuery();
                }

                string indexSql = @"
CREATE INDEX IF NOT EXISTS idx_friendships_req ON Friendships(RequesterID);
CREATE INDEX IF NOT EXISTS idx_friendships_add ON Friendships(AddresseeID);
CREATE INDEX IF NOT EXISTS idx_posts_user_post ON ExpensePosts(UserID, PostID DESC);
CREATE INDEX IF NOT EXISTS idx_items_post ON ExpenseItems(PostID);
CREATE INDEX IF NOT EXISTS idx_splits_post ON SplitBills(PostID);
CREATE INDEX IF NOT EXISTS idx_splits_debtor ON SplitBills(DebtorID);
CREATE INDEX IF NOT EXISTS idx_likes_post ON PostLikes(PostID);
CREATE INDEX IF NOT EXISTS idx_dm_sender_msg ON DirectMessages(SenderID, MessageID DESC);
CREATE INDEX IF NOT EXISTS idx_dm_recv_msg ON DirectMessages(ReceiverID, MessageID DESC);
CREATE INDEX IF NOT EXISTS idx_dm_unread ON DirectMessages(ReceiverID, IsRead);";
                using var idxCmd = conn.CreateCommand();
                idxCmd.CommandText = indexSql;
                idxCmd.ExecuteNonQuery();
            }
        }

        public LoginResponseDto HandleLogin(LoginRequestDto? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Username))
                return new LoginResponseDto { Success = false, Message = "Tên tài khoản không được để trống!" };
            if (string.IsNullOrWhiteSpace(req.Password))
                return new LoginResponseDto { Success = false, Message = "Vui lòng nhập mật khẩu!" };

            string rawInput = req.Username.Trim().TrimStart('@');
            string cleanUsername = rawInput.ToLowerInvariant().Replace(" ", "");
            string rawLower = rawInput.ToLowerInvariant();
            string passInput = req.Password.Trim();

            lock (writeLock)
            {
                using var conn = OpenConnection();
                if (req.IsRegister)
                {
                    using (var chk = conn.CreateCommand())
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM Users WHERE VN_LOWER(Username) = @u";
                        chk.Parameters.AddWithValue("@u", cleanUsername);
                        if (Convert.ToInt32(chk.ExecuteScalar()) > 0)
                        {
                            return new LoginResponseDto
                            {
                                Success = false,
                                Message = "ID người dùng này đã tồn tại! Vui lòng chọn ID khác hoặc Đăng nhập."
                            };
                        }
                    }

                    int initBudget = req.InitialBudget >= 0 ? req.InitialBudget : 0;
                    string displayFullName = string.IsNullOrWhiteSpace(req.FullName) ? rawInput : req.FullName.Trim();
                    string passHash = ServerCommon.HashPassword(passInput);

                    using var ins = conn.CreateCommand();
                    ins.CommandText = @"INSERT INTO Users (Username, PasswordHash, FullName, MonthlyBudget)
                                        VALUES (@u, @p, @fn, @mb);
                                        SELECT last_insert_rowid();";
                    ins.Parameters.AddWithValue("@u", cleanUsername);
                    ins.Parameters.AddWithValue("@p", passHash);
                    ins.Parameters.AddWithValue("@fn", displayFullName);
                    ins.Parameters.AddWithValue("@mb", initBudget);
                    int newId = Convert.ToInt32(ins.ExecuteScalar());

                    return new LoginResponseDto
                    {
                        Success = true,
                        UserId = newId,
                        Username = cleanUsername,
                        FullName = displayFullName,
                        MonthlyBudget = initBudget,
                        Message = "Tạo tài khoản thành công!"
                    };
                }
                else
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"SELECT UserID, Username, FullName, IFNULL(MonthlyBudget, 0), PasswordHash, IFNULL(AvatarPath, '')
                                        FROM Users
                                        WHERE VN_LOWER(Username) = @u OR VN_LOWER(Username) = @raw
                                        ORDER BY CASE WHEN VN_LOWER(Username) = @u THEN 0 ELSE 1 END, UserID
                                        LIMIT 1";
                    cmd.Parameters.AddWithValue("@u", cleanUsername);
                    cmd.Parameters.AddWithValue("@raw", rawLower);
                    int uid;
                    string uname;
                    string fname;
                    int budget;
                    string storedHash;
                    string avatarPath;
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read())
                        {
                            return new LoginResponseDto
                            {
                                Success = false,
                                Message = "Tài khoản chưa tồn tại! Hãy chuyển sang tab Tạo tài khoản mới."
                            };
                        }

                        uid = r.GetInt32(0);
                        uname = r.GetString(1);
                        fname = r.GetString(2).Replace(" (Bạn)", "").Trim();
                        budget = r.GetInt32(3);
                        storedHash = r.GetString(4);
                        avatarPath = r.IsDBNull(5) ? "" : r.GetString(5);
                    }

                    if (!ServerCommon.VerifyPassword(passInput, storedHash, out bool needsRehash))
                    {
                        return new LoginResponseDto
                        {
                            Success = false,
                            Message = "Mật khẩu không chính xác! Vui lòng kiểm tra lại."
                        };
                    }

                    if (needsRehash)
                    {
                        try
                        {
                            using var rehashCmd = conn.CreateCommand();
                            rehashCmd.CommandText = "UPDATE Users SET PasswordHash = @ph WHERE UserID = @uid";
                            rehashCmd.Parameters.AddWithValue("@ph", ServerCommon.HashPassword(passInput));
                            rehashCmd.Parameters.AddWithValue("@uid", uid);
                            rehashCmd.ExecuteNonQuery();
                        }
                        catch { }
                    }

                    return new LoginResponseDto
                    {
                        Success = true,
                        UserId = uid,
                        Username = uname,
                        FullName = fname,
                        MonthlyBudget = budget,
                        AvatarBase64 = ServerCommon.ReadImageFileAsBase64(storageFolder, avatarPath),
                        Message = "OK"
                    };
                }
            }
        }

        public SyncDataResponseDto BuildSyncDataForUser(int userId, HashSet<int> onlineUserIds)
        {
            var res = new SyncDataResponseDto { MonthlyBudget = 3500000 };
            var userAvatarCache = new Dictionary<int, string>();
            string ResolveAvatarBase64(int uid, string? avatarPath)
            {
                if (userAvatarCache.TryGetValue(uid, out string? cached))
                    return cached;
                string b64 = ServerCommon.ReadImageFileAsBase64(storageFolder, avatarPath);
                userAvatarCache[uid] = b64;
                return b64;
            }

            using var conn = OpenConnection();
            DateTime nowVn = ServerCommon.NowVn();
            res.CurrentMonthLabel = $"Tháng {nowVn.Month}/{nowVn.Year}";
            DateTime? expenseResetDt = null;

            using (var cmdB = conn.CreateCommand())
            {
                cmdB.CommandText = "SELECT Username, FullName, IFNULL(MonthlyBudget, 0), IFNULL(AvatarPath, ''), IFNULL(ExpenseResetAt, '') FROM Users WHERE UserID = @uid";
                cmdB.Parameters.AddWithValue("@uid", userId);
                using var r = cmdB.ExecuteReader();
                if (r.Read())
                {
                    res.MyUsername = r.IsDBNull(0) ? "" : r.GetString(0);
                    res.MyFullName = (r.IsDBNull(1) ? "" : r.GetString(1)).Replace(" (Bạn)", "").Trim();
                    res.MonthlyBudget = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                    res.MyAvatarBase64 = ResolveAvatarBase64(userId, r.IsDBNull(3) ? "" : r.GetString(3));
                    string rawReset = r.IsDBNull(4) ? "" : r.GetString(4);
                    if (!string.IsNullOrWhiteSpace(rawReset) && DateTime.TryParse(rawReset, out DateTime parsedReset))
                    {
                        expenseResetDt = parsedReset;
                        res.ExpenseResetAt = parsedReset.ToString("HH:mm dd/MM/yyyy");
                    }
                }
            }

            using (var cmdCB = conn.CreateCommand())
            {
                cmdCB.CommandText = "SELECT Category, BudgetLimit FROM UserCategoryBudgets WHERE UserID = @uid";
                cmdCB.Parameters.AddWithValue("@uid", userId);
                using var r = cmdCB.ExecuteReader();
                while (r.Read()) res.CategoryBudgets[r.GetString(0)] = r.GetInt32(1);
            }
            res.MonthlyBudget = res.CategoryBudgets.Values.Where(v => v > 0).Sum();
            res.MonthlyBudget = res.CategoryBudgets.Values.Where(v => v > 0).Sum();
            res.MonthlyBudget = res.CategoryBudgets.Values.Where(v => v > 0).Sum();

            var friendIds = new HashSet<int>();
            var outgoingPendingIds = new HashSet<int>();
            var incomingPendingDates = new Dictionary<int, string>();
            using (var cmdF = conn.CreateCommand())
            {
                cmdF.CommandText = @"SELECT RequesterID, AddresseeID, Status, IFNULL(CreatedAt, '') FROM Friendships
                                     WHERE RequesterID = @uid OR AddresseeID = @uid";
                cmdF.Parameters.AddWithValue("@uid", userId);
                using var r = cmdF.ExecuteReader();
                while (r.Read())
                {
                    int reqId = r.GetInt32(0);
                    int addId = r.GetInt32(1);
                    string status = r.IsDBNull(2) ? "Accepted" : r.GetString(2);
                    string created = r.IsDBNull(3) ? "" : r.GetString(3);
                    if (string.Equals(status, "Accepted", StringComparison.OrdinalIgnoreCase))
                    {
                        friendIds.Add(reqId == userId ? addId : reqId);
                    }
                    else if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
                    {
                        if (reqId == userId)
                            outgoingPendingIds.Add(addId);
                        else
                            incomingPendingDates[reqId] = ParseStoredDate(created).ToString("HH:mm dd/MM");
                    }
                }
            }

            using (var cmdU = conn.CreateCommand())
            {
                cmdU.CommandText = "SELECT UserID, Username, FullName, IFNULL(AvatarPath, '') FROM Users WHERE UserID <> @uid ORDER BY FullName ASC";
                cmdU.Parameters.AddWithValue("@uid", userId);
                using var r = cmdU.ExecuteReader();
                while (r.Read())
                {
                    int uid = r.GetInt32(0);
                    string uname = r.GetString(1);
                    string fname = r.GetString(2).Replace(" (Bạn)", "").Trim();
                    string avatarB64 = ResolveAvatarBase64(uid, r.IsDBNull(3) ? "" : r.GetString(3));
                    bool isOnline = onlineUserIds.Contains(uid);
                    string status = friendIds.Contains(uid)
                        ? "Friend"
                        : outgoingPendingIds.Contains(uid)
                            ? "OutgoingPending"
                            : incomingPendingDates.ContainsKey(uid)
                                ? "IncomingPending"
                                : "None";

                    var dto = new FriendDto
                    {
                        UserId = uid,
                        Username = "@" + uname,
                        FullName = fname,
                        IsOnline = isOnline,
                        FriendStatus = status,
                        AvatarBase64 = avatarB64
                    };
                    if (friendIds.Contains(uid))
                    {
                        res.MyFriends.Add(dto);
                    }
                    else
                    {
                        res.SuggestedUsers.Add(dto);
                        if (incomingPendingDates.TryGetValue(uid, out string? reqTime))
                        {
                            res.IncomingFriendRequests.Add(new FriendRequestDto
                            {
                                RequesterId = uid,
                                Username = "@" + uname,
                                FullName = fname,
                                IsOnline = isOnline,
                                CreatedAt = reqTime,
                                AvatarBase64 = avatarB64
                            });
                        }
                    }
                }
            }

            var visibleAuthorIds = new HashSet<int>(friendIds) { userId };
            string visibleAuthorCsv = string.Join(",", visibleAuthorIds);

            var postMap = new Dictionary<int, PostDto>();
            using (var cmdP = conn.CreateCommand())
            {
                cmdP.CommandText = $@"SELECT p.PostID, p.UserID, u.FullName, p.ImagePath, p.Caption, p.IsExpenseTracked, p.TotalAmount, p.CreatedAt,
                                             i.ItemName, i.Category, IFNULL(u.AvatarPath, '')
                                      FROM ExpensePosts p
                                      INNER JOIN Users u ON p.UserID = u.UserID
                                      LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                      WHERE p.UserID IN ({visibleAuthorCsv})
                                      ORDER BY p.PostID DESC
                                      LIMIT 200";
                using var r = cmdP.ExecuteReader();
                while (r.Read())
                {
                    int postId = r.GetInt32(0);
                    int authorId = r.GetInt32(1);
                    string imgPath = r.IsDBNull(3) ? "" : r.GetString(3);
                    DateTime createdAt = ParseStoredDate(r.IsDBNull(7) ? null : r.GetString(7));
                    string authorName = r.GetString(2).Replace(" (Bạn)", "").Trim();
                    string authorAvatarB64 = ResolveAvatarBase64(authorId, r.IsDBNull(10) ? "" : r.GetString(10));

                    bool inCycle = createdAt.Year == nowVn.Year && createdAt.Month == nowVn.Month &&
                                   (!expenseResetDt.HasValue || createdAt > expenseResetDt.Value);

                    var postDto = new PostDto
                    {
                        PostId = postId,
                        AuthorId = authorId,
                        AuthorName = authorName,
                        AuthorAvatarBase64 = authorAvatarB64,
                        IsAuthorOnline = onlineUserIds.Contains(authorId),
                        ImageBase64 = ServerCommon.ReadImageFileAsBase64(storageFolder, imgPath),
                        CaptionInside = r.IsDBNull(4) ? "" : r.GetString(4),
                        HasTag = !r.IsDBNull(5) && r.GetInt32(5) != 0,
                        Amount = r.IsDBNull(6) ? 0 : r.GetInt32(6),
                        Time = createdAt.ToString("HH:mm dd/MM"),
                        NoteTop = r.IsDBNull(8) ? "" : r.GetString(8),
                        Category = r.IsDBNull(9) ? "🍜 Đồ ăn/Thức uống" : r.GetString(9),
                        CountsInCurrentCycle = inCycle
                    };
                    res.Posts.Add(postDto);
                    postMap[postId] = postDto;
                }
            }

            if (res.Posts.Count > 0)
            {
                string postIdCsv = string.Join(",", postMap.Keys);

                using (var cmdT = conn.CreateCommand())
                {
                    cmdT.CommandText = $@"SELECT DISTINCT t.PostID, u.FullName
                                          FROM (
                                              SELECT PostID, UserID FROM PostTags WHERE PostID IN ({postIdCsv})
                                              UNION
                                              SELECT PostID, DebtorID AS UserID FROM SplitBills WHERE PostID IN ({postIdCsv})
                                          ) t
                                          INNER JOIN Users u ON t.UserID = u.UserID";
                    using var r = cmdT.ExecuteReader();
                    while (r.Read())
                    {
                        if (postMap.TryGetValue(r.GetInt32(0), out var pDto))
                        {
                            pDto.TaggedFriends.Add(r.GetString(1).Replace(" (Bạn)", "").Trim());
                        }
                    }
                }

                using (var cmdL = conn.CreateCommand())
                {
                    cmdL.CommandText = $@"SELECT l.PostID, l.UserID, u.FullName
                                          FROM PostLikes l
                                          INNER JOIN Users u ON l.UserID = u.UserID
                                          WHERE l.PostID IN ({postIdCsv})
                                          ORDER BY l.PostID DESC, l.CreatedAt ASC";
                    using var r = cmdL.ExecuteReader();
                    while (r.Read())
                    {
                        if (postMap.TryGetValue(r.GetInt32(0), out var pDto))
                        {
                            int likerId = r.GetInt32(1);
                            string likerName = r.GetString(2).Replace(" (Bạn)", "").Trim();
                            pDto.LikedByNames.Add(likerName);
                            if (likerId == userId) pDto.IsLikedByMe = true;
                        }
                    }
                }

                foreach (var post in res.Posts)
                {
                    post.LikeCount = post.LikedByNames.Count;
                }
            }

            using (var cmdS = conn.CreateCommand())
            {
                cmdS.CommandText = @"SELECT s.SplitID, s.PostID, p.UserID AS CreditorID, uCred.FullName AS CreditorName,
                                            s.DebtorID, uDebt.FullName AS DebtorName,
                                            IFNULL(i.ItemName, IFNULL(p.Caption, '')) AS Title,
                                            IFNULL(i.Category, '🍜 Đồ ăn/Thức uống') AS Category,
                                            p.TotalAmount, s.AmountOwed, s.IsPaid, s.ProofImagePath, s.StatusNote, s.CreatedAt
                                     FROM SplitBills s
                                     INNER JOIN ExpensePosts p ON s.PostID = p.PostID
                                     INNER JOIN Users uCred ON p.UserID = uCred.UserID
                                     INNER JOIN Users uDebt ON s.DebtorID = uDebt.UserID
                                     LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                     WHERE s.DebtorID = @uid OR p.UserID = @uid
                                     ORDER BY s.SplitID DESC";
                cmdS.Parameters.AddWithValue("@uid", userId);
                using var r = cmdS.ExecuteReader();
                while (r.Read())
                {
                    string proofPath = r.IsDBNull(11) ? "" : r.GetString(11);
                    DateTime created = ParseStoredDate(r.IsDBNull(13) ? null : r.GetString(13));
                    string credName = r.GetString(3).Replace(" (Bạn)", "").Trim();
                    string debtName = r.GetString(5).Replace(" (Bạn)", "").Trim();

                    bool inCycle = created.Year == nowVn.Year && created.Month == nowVn.Month &&
                                   (!expenseResetDt.HasValue || created > expenseResetDt.Value);

                    res.SplitBills.Add(new SplitBillDto
                    {
                        SplitId = r.GetInt32(0),
                        PostId = r.GetInt32(1),
                        CreditorId = r.GetInt32(2),
                        CreditorName = credName,
                        DebtorId = r.GetInt32(4),
                        DebtorName = debtName,
                        Title = r.GetString(6),
                        Category = r.GetString(7),
                        TotalAmount = r.GetInt32(8),
                        AmountOwed = r.GetInt32(9),
                        SplitDetail = $"{credName} tag {debtName}",
                        IsPaid = r.GetInt32(10) != 0,
                        IsSentProof = !string.IsNullOrEmpty(proofPath),
                        ProofImageBase64 = ServerCommon.ReadImageFileAsBase64(storageFolder, proofPath),
                        StatusNote = r.IsDBNull(12) ? "" : r.GetString(12),
                        Time = created.ToString("HH:mm dd/MM"),
                        CountsInCurrentCycle = inCycle
                    });
                }
            }

            using (var cmdM = conn.CreateCommand())
            {
                cmdM.CommandText = @"SELECT m.MessageID, m.SenderID, u.FullName, m.ReceiverID, m.Content, m.IsRead, m.CreatedAt
                                     FROM DirectMessages m
                                     INNER JOIN Users u ON m.SenderID = u.UserID
                                     WHERE m.SenderID = @uid OR m.ReceiverID = @uid
                                     ORDER BY m.MessageID DESC
                                     LIMIT 250";
                cmdM.Parameters.AddWithValue("@uid", userId);
                using var r = cmdM.ExecuteReader();
                while (r.Read())
                {
                    DateTime created = ParseStoredDate(r.IsDBNull(6) ? null : r.GetString(6));
                    res.Messages.Add(new ChatMessageDto
                    {
                        MessageId = r.GetInt32(0),
                        SenderId = r.GetInt32(1),
                        SenderName = r.GetString(2).Replace(" (Bạn)", "").Trim(),
                        ReceiverId = r.GetInt32(3),
                        Content = r.IsDBNull(4) ? "" : r.GetString(4),
                        IsRead = !r.IsDBNull(5) && r.GetInt32(5) != 0,
                        CreatedAt = created.ToString("HH:mm dd/MM")
                    });
                }
            }
            res.Messages.Reverse();

            return res;
        }

        public void SaveNewPost(PostDto dto)
        {
            string savedFileName = ServerCommon.SaveBase64ToImageFile(storageFolder, dto.ImageBase64, "post");
            string nowIso = ServerCommon.NowVn().ToString("yyyy-MM-dd HH:mm:ss.fff");
            int safeAmount = dto.HasTag ? Math.Clamp(dto.Amount, 0, 1_000_000_000) : 0;
            string safeCaption = (dto.CaptionInside ?? "").Trim();
            if (safeCaption.Length > 500) safeCaption = safeCaption[..500];
            string safeNoteTop = (dto.NoteTop ?? "").Trim();
            if (safeNoteTop.Length > 120) safeNoteTop = safeNoteTop[..120];

            lock (writeLock)
            {
                using var conn = OpenConnection();
                int newPostId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"INSERT INTO ExpensePosts (UserID, ImagePath, Caption, IsPublicToFriends, IsExpenseTracked, TotalAmount, CreatedAt)
                                        VALUES (@uid, @img, @cap, 1, @tracked, @amt, @now);
                                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@uid", dto.AuthorId);
                    cmd.Parameters.AddWithValue("@img", savedFileName);
                    cmd.Parameters.AddWithValue("@cap", safeCaption);
                    cmd.Parameters.AddWithValue("@tracked", dto.HasTag ? 1 : 0);
                    cmd.Parameters.AddWithValue("@amt", safeAmount);
                    cmd.Parameters.AddWithValue("@now", nowIso);
                    newPostId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                if (newPostId > 0 && dto.TaggedFriends != null && dto.TaggedFriends.Count > 0)
                {
                    var taggedUserIds = new HashSet<int>();
                    foreach (string friendName in dto.TaggedFriends)
                    {
                        int? taggedUid = GetUserIdByName(conn, friendName);
                        if (taggedUid.HasValue && taggedUid.Value != dto.AuthorId && taggedUserIds.Add(taggedUid.Value))
                        {
                            using var cmdTag = conn.CreateCommand();
                            cmdTag.CommandText = "INSERT OR IGNORE INTO PostTags (PostID, UserID) VALUES (@pid, @uid)";
                            cmdTag.Parameters.AddWithValue("@pid", newPostId);
                            cmdTag.Parameters.AddWithValue("@uid", taggedUid.Value);
                            cmdTag.ExecuteNonQuery();
                        }
                    }

                    if (dto.HasTag && safeAmount > 0 && taggedUserIds.Count > 0)
                    {
                        int share = safeAmount / (taggedUserIds.Count + 1);
                        if (share > 0)
                        {
                            foreach (int debtorId in taggedUserIds)
                            {
                                using var cmdS = conn.CreateCommand();
                                cmdS.CommandText = @"INSERT INTO SplitBills (PostID, DebtorID, AmountOwed, IsPaid, StatusNote, CreatedAt)
                                                     VALUES (@pid, @did, @owed, 0, 'Chưa đính kèm ảnh chuyển khoản', @now)";
                                cmdS.Parameters.AddWithValue("@pid", newPostId);
                                cmdS.Parameters.AddWithValue("@did", debtorId);
                                cmdS.Parameters.AddWithValue("@owed", share);
                                cmdS.Parameters.AddWithValue("@now", nowIso);
                                cmdS.ExecuteNonQuery();
                            }
                        }
                    }
                }

                if (dto.HasTag && newPostId > 0)
                {
                    using (var cmdI = conn.CreateCommand())
                    {
                        cmdI.CommandText = @"INSERT INTO ExpenseItems (PostID, ItemName, Amount, Category, PosX, PosY)
                                             VALUES (@pid, @name, @amt, @cat, 0.5, 0.5)";
                        cmdI.Parameters.AddWithValue("@pid", newPostId);
                        cmdI.Parameters.AddWithValue("@name", safeNoteTop);
                        cmdI.Parameters.AddWithValue("@amt", safeAmount);
                        cmdI.Parameters.AddWithValue("@cat", dto.Category ?? "🍜 Đồ ăn/Thức uống");
                        cmdI.ExecuteNonQuery();
                    }
                }
            }
        }

        public AddFriendResponseDto AddFriend(AddFriendRequestDto? req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (req == null || string.IsNullOrEmpty(kw))
                return new AddFriendResponseDto { Success = false, Message = "Vui lòng nhập tên hoặc username cần kết bạn!" };

            lock (writeLock)
            {
                using var conn = OpenConnection();
                int? targetId = GetUserIdByName(conn, kw);
                if (!targetId.HasValue)
                    return new AddFriendResponseDto { Success = false, Message = $"Không tìm thấy người dùng '{kw}' trên hệ thống!" };
                if (targetId.Value == req.RequesterId)
                    return new AddFriendResponseDto { Success = false, Message = "Bạn không thể tự kết bạn với chính mình!" };

                int? existingSender = null;
                string? existingStatus = null;
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = @"SELECT RequesterID, Status FROM Friendships
                                        WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)
                                        LIMIT 1";
                    chk.Parameters.AddWithValue("@r", req.RequesterId);
                    chk.Parameters.AddWithValue("@a", targetId.Value);
                    using var r = chk.ExecuteReader();
                    if (r.Read())
                    {
                        existingSender = r.GetInt32(0);
                        existingStatus = r.IsDBNull(1) ? "Accepted" : r.GetString(1);
                    }
                }

                if (existingSender.HasValue)
                {
                    if (string.Equals(existingStatus, "Accepted", StringComparison.OrdinalIgnoreCase))
                        return new AddFriendResponseDto { Success = false, Message = $"Bạn đã kết nối bạn bè với '{kw}' trước đó rồi!" };

                    if (existingSender.Value == targetId.Value)
                    {
                        using var acc = conn.CreateCommand();
                        acc.CommandText = @"UPDATE Friendships SET Status = 'Accepted'
                                            WHERE RequesterID = @t AND AddresseeID = @r";
                        acc.Parameters.AddWithValue("@t", targetId.Value);
                        acc.Parameters.AddWithValue("@r", req.RequesterId);
                        acc.ExecuteNonQuery();
                        return new AddFriendResponseDto { Success = true, Message = $"✓ Bạn và '{kw}' đã trở thành bạn bè!" };
                    }

                    return new AddFriendResponseDto { Success = false, Message = $"Bạn đã gửi lời mời kết bạn tới '{kw}' rồi, đang chờ xác nhận!" };
                }

                using (var ins = conn.CreateCommand())
                {
                    ins.CommandText = "INSERT INTO Friendships (RequesterID, AddresseeID, Status, CreatedAt) VALUES (@r, @a, 'Pending', @now)";
                    ins.Parameters.AddWithValue("@r", req.RequesterId);
                    ins.Parameters.AddWithValue("@a", targetId.Value);
                    ins.Parameters.AddWithValue("@now", ServerCommon.NowVn().ToString("yyyy-MM-dd HH:mm:ss"));
                    ins.ExecuteNonQuery();
                }

                return new AddFriendResponseDto { Success = true, Message = $"✓ Đã gửi lời mời kết bạn tới '{kw}'!" };
            }
        }

        public AddFriendResponseDto RespondFriendRequest(RespondFriendRequestDto? req)
        {
            if (req == null || req.RequesterId <= 0 || req.AddresseeId <= 0)
                return new AddFriendResponseDto { Success = false, Message = "Yêu cầu không hợp lệ!" };

            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                if (req.Accept)
                {
                    cmd.CommandText = @"UPDATE Friendships SET Status = 'Accepted'
                                        WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'";
                    cmd.Parameters.AddWithValue("@r", req.RequesterId);
                    cmd.Parameters.AddWithValue("@a", req.AddresseeId);
                    return cmd.ExecuteNonQuery() > 0
                        ? new AddFriendResponseDto { Success = true, Message = "✓ Đã chấp nhận lời mời kết bạn!" }
                        : new AddFriendResponseDto { Success = false, Message = "Lời mời kết bạn không còn tồn tại." };
                }
                else
                {
                    cmd.CommandText = @"DELETE FROM Friendships
                                        WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'";
                    cmd.Parameters.AddWithValue("@r", req.RequesterId);
                    cmd.Parameters.AddWithValue("@a", req.AddresseeId);
                    return cmd.ExecuteNonQuery() > 0
                        ? new AddFriendResponseDto { Success = true, Message = "Đã từ chối lời mời kết bạn." }
                        : new AddFriendResponseDto { Success = false, Message = "Lời mời kết bạn không còn tồn tại." };
                }
            }
        }

        public bool TogglePostLike(ToggleLikeRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM PostLikes WHERE PostID = @pid AND UserID = @uid";
                del.Parameters.AddWithValue("@pid", req.PostId);
                del.Parameters.AddWithValue("@uid", req.UserId);
                if (del.ExecuteNonQuery() > 0) return false;

                using var chk = conn.CreateCommand();
                chk.CommandText = "SELECT COUNT(1) FROM ExpensePosts WHERE PostID = @pid";
                chk.Parameters.AddWithValue("@pid", req.PostId);
                if (Convert.ToInt32(chk.ExecuteScalar()) == 0) return false;

                using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO PostLikes (PostID, UserID, CreatedAt) VALUES (@pid, @uid, @now)";
                ins.Parameters.AddWithValue("@pid", req.PostId);
                ins.Parameters.AddWithValue("@uid", req.UserId);
                ins.Parameters.AddWithValue("@now", ServerCommon.NowVn().ToString("yyyy-MM-dd HH:mm:ss"));
                ins.ExecuteNonQuery();
                return true;
            }
        }

        public ChatMessageDto? SaveChatMessage(SendChatRequestDto? req)
        {
            string text = (req?.Content ?? "").Trim();
            if (req == null || req.SenderId <= 0 || req.ReceiverId <= 0 || req.SenderId == req.ReceiverId || string.IsNullOrEmpty(text))
                return null;
            if (text.Length > 2000) text = text[..2000];

            DateTime now = ServerCommon.NowVn();
            lock (writeLock)
            {
                using var conn = OpenConnection();
                string senderName = "Bạn bè";
                using (var ucmd = conn.CreateCommand())
                {
                    ucmd.CommandText = "SELECT FullName FROM Users WHERE UserID = @uid";
                    ucmd.Parameters.AddWithValue("@uid", req.SenderId);
                    object? v = ucmd.ExecuteScalar();
                    if (v != null && v != DBNull.Value)
                        senderName = v.ToString()!.Replace(" (Bạn)", "").Trim();
                }

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"INSERT INTO DirectMessages (SenderID, ReceiverID, Content, IsRead, CreatedAt)
                                    VALUES (@sid, @rid, @content, 0, @now);
                                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@sid", req.SenderId);
                cmd.Parameters.AddWithValue("@rid", req.ReceiverId);
                cmd.Parameters.AddWithValue("@content", text);
                cmd.Parameters.AddWithValue("@now", now.ToString("yyyy-MM-dd HH:mm:ss"));
                int msgId = Convert.ToInt32(cmd.ExecuteScalar());

                return new ChatMessageDto
                {
                    MessageId = msgId,
                    SenderId = req.SenderId,
                    SenderName = senderName,
                    ReceiverId = req.ReceiverId,
                    Content = text,
                    IsRead = false,
                    CreatedAt = now.ToString("HH:mm dd/MM")
                };
            }
        }

        public void MarkChatRead(MarkChatReadRequestDto? req)
        {
            if (req == null || req.UserId <= 0 || req.PeerId <= 0) return;
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE DirectMessages SET IsRead = 1 WHERE SenderID = @peer AND ReceiverID = @uid AND IsRead = 0";
                cmd.Parameters.AddWithValue("@peer", req.PeerId);
                cmd.Parameters.AddWithValue("@uid", req.UserId);
                cmd.ExecuteNonQuery();
            }
        }

        public AddFriendResponseDto RemoveFriend(AddFriendRequestDto? req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (req == null || string.IsNullOrEmpty(kw))
                return new AddFriendResponseDto { Success = false, Message = "Không xác định được bạn bè cần xóa!" };

            lock (writeLock)
            {
                using var conn = OpenConnection();
                int? targetId = GetUserIdByName(conn, kw);
                if (!targetId.HasValue)
                    return new AddFriendResponseDto { Success = false, Message = $"Không tìm thấy người dùng '{kw}'!" };

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"DELETE FROM Friendships
                                    WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)";
                cmd.Parameters.AddWithValue("@r", req.RequesterId);
                cmd.Parameters.AddWithValue("@a", targetId.Value);
                if (cmd.ExecuteNonQuery() > 0)
                    return new AddFriendResponseDto { Success = true, Message = $"Đã hủy kết bạn với '{kw}'." };

                return new AddFriendResponseDto { Success = false, Message = $"Bạn và '{kw}' hiện không phải bạn bè." };
            }
        }

        public void SaveProofImage(UploadProofRequestDto req)
        {
            string fileName = ServerCommon.SaveBase64ToImageFile(storageFolder, req.ProofImageBase64, $"proof_{req.SplitId}");
            if (string.IsNullOrEmpty(fileName)) return;

            string oldProofPath = "";
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using (var oldCmd = conn.CreateCommand())
                {
                    oldCmd.CommandText = "SELECT IFNULL(ProofImagePath, '') FROM SplitBills WHERE SplitID = @sid";
                    oldCmd.Parameters.AddWithValue("@sid", req.SplitId);
                    oldProofPath = oldCmd.ExecuteScalar()?.ToString() ?? "";
                }

                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE SplitBills SET ProofImagePath = @path, StatusNote = @note WHERE SplitID = @sid";
                cmd.Parameters.AddWithValue("@path", fileName);
                cmd.Parameters.AddWithValue("@note", $"Đã gửi ảnh bill lúc {ServerCommon.NowVn():HH:mm}");
                cmd.Parameters.AddWithValue("@sid", req.SplitId);
                cmd.ExecuteNonQuery();
            }

            if (!string.IsNullOrEmpty(oldProofPath) && !string.Equals(oldProofPath, fileName, StringComparison.OrdinalIgnoreCase))
            {
                ServerCommon.DeleteImageFileIfExists(storageFolder, oldProofPath);
            }
        }

        public void VerifySplitBill(VerifyBillRequestDto req)
        {
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE SplitBills SET IsPaid = 1, PaidAt = @now, StatusNote = @note WHERE SplitID = @sid";
                cmd.Parameters.AddWithValue("@now", ServerCommon.NowVn().ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.Parameters.AddWithValue("@note", $"{req.VerifierName} đã xác nhận hoàn tất!");
                cmd.Parameters.AddWithValue("@sid", req.SplitId);
                cmd.ExecuteNonQuery();
            }
        }

        public void UpdateUserBudget(UpdateBudgetRequestDto req)
        {
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE Users SET MonthlyBudget = @b WHERE UserID = @uid";
                cmd.Parameters.AddWithValue("@b", Math.Max(0, req.NewMonthlyBudget));
                cmd.Parameters.AddWithValue("@uid", req.UserId);
                cmd.ExecuteNonQuery();
            }
        }

        public void UpdateCategoryBudget(UpdateCategoryBudgetRequestDto? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Category) || req.NewLimit < 0) return;
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                if (req.NewLimit == 0)
                {
                    cmd.CommandText = "DELETE FROM UserCategoryBudgets WHERE UserID = @uid AND Category = @cat";
                    cmd.Parameters.AddWithValue("@uid", req.UserId);
                    cmd.Parameters.AddWithValue("@cat", req.Category);
                    cmd.ExecuteNonQuery();
                }
                else
                {
                    cmd.CommandText = @"INSERT INTO UserCategoryBudgets (UserID, Category, BudgetLimit)
                                        VALUES (@uid, @cat, @lim)
                                        ON CONFLICT(UserID, Category) DO UPDATE SET BudgetLimit = excluded.BudgetLimit";
                    cmd.Parameters.AddWithValue("@uid", req.UserId);
                    cmd.Parameters.AddWithValue("@cat", req.Category);
                    cmd.Parameters.AddWithValue("@lim", req.NewLimit);
                    cmd.ExecuteNonQuery();
                }

                using var syncCmd = conn.CreateCommand();
                syncCmd.CommandText = "UPDATE Users SET MonthlyBudget = (SELECT IFNULL(SUM(BudgetLimit), 0) FROM UserCategoryBudgets WHERE UserID = @uid) WHERE UserID = @uid";
                syncCmd.Parameters.AddWithValue("@uid", req.UserId);
                syncCmd.ExecuteNonQuery();
            }
        }

        private static int? GetUserIdByName(SqliteConnection conn, string nameOrHandle)
        {
            string clean = nameOrHandle.Trim().TrimStart('@').ToLowerInvariant();
            string noSpace = clean.Replace(" ", "");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT UserID FROM Users
                                WHERE VN_LOWER(FullName) = @n
                                   OR VN_LOWER(REPLACE(FullName, ' (Bạn)', '')) = @n
                                   OR VN_LOWER(Username) = @n
                                   OR VN_LOWER(Username) = @ns
                                ORDER BY CASE WHEN VN_LOWER(Username) = @ns THEN 0
                                              WHEN VN_LOWER(Username) = @n THEN 1
                                              ELSE 2 END, UserID
                                LIMIT 1";
            cmd.Parameters.AddWithValue("@n", clean);
            cmd.Parameters.AddWithValue("@ns", noSpace);
            object? val = cmd.ExecuteScalar();
            return val != null && val != DBNull.Value ? Convert.ToInt32(val) : null;
        }

        public UpdateProfileResponseDto UpdateUserProfile(UpdateProfileRequestDto? req)
        {
            if (req == null || req.UserId <= 0)
                return new UpdateProfileResponseDto { Success = false, Message = "Phiên đăng nhập không hợp lệ!" };

            lock (writeLock)
            {
                using var conn = OpenConnection();

                string currentUsername = "";
                string currentFullName = "";
                string currentAvatarPath = "";
                using (var getCmd = conn.CreateCommand())
                {
                    getCmd.CommandText = "SELECT Username, FullName, IFNULL(AvatarPath, '') FROM Users WHERE UserID = @uid";
                    getCmd.Parameters.AddWithValue("@uid", req.UserId);
                    using var r = getCmd.ExecuteReader();
                    if (!r.Read())
                        return new UpdateProfileResponseDto { Success = false, Message = "Không tìm thấy tài khoản!" };

                    currentUsername = r.GetString(0);
                    currentFullName = r.GetString(1).Replace(" (Bạn)", "").Trim();
                    currentAvatarPath = r.IsDBNull(2) ? "" : r.GetString(2);
                }

                string nextFullName = currentFullName;
                if (req.UpdateFullName)
                {
                    string cleanName = (req.NewFullName ?? "").Replace(" (Bạn)", "").Trim();
                    if (string.IsNullOrWhiteSpace(cleanName))
                        return new UpdateProfileResponseDto { Success = false, Message = "Tên hiển thị không được để trống!" };
                    nextFullName = cleanName.Length > 100 ? cleanName.Substring(0, 100) : cleanName;
                }

                string nextUsername = currentUsername;
                if (req.UpdateUsername)
                {
                    string rawId = (req.NewUsername ?? "").Trim().TrimStart('@');
                    string cleanId = rawId.ToLowerInvariant().Replace(" ", "");
                    if (string.IsNullOrWhiteSpace(cleanId) || cleanId.Length < 2)
                        return new UpdateProfileResponseDto { Success = false, Message = "ID người dùng phải có ít nhất 2 ký tự (không khoảng trắng)!" };
                    if (cleanId.Length > 50)
                        return new UpdateProfileResponseDto { Success = false, Message = "ID người dùng tối đa 50 ký tự!" };

                    using var chk = conn.CreateCommand();
                    chk.CommandText = "SELECT COUNT(1) FROM Users WHERE VN_LOWER(Username) = @u AND UserID <> @uid";
                    chk.Parameters.AddWithValue("@u", cleanId);
                    chk.Parameters.AddWithValue("@uid", req.UserId);
                    if (Convert.ToInt32(chk.ExecuteScalar()) > 0)
                        return new UpdateProfileResponseDto { Success = false, Message = $"ID @{cleanId} đã có người sử dụng! Vui lòng chọn ID khác." };

                    nextUsername = cleanId;
                }

                string nextAvatarPath = currentAvatarPath;
                if (req.UpdateAvatar)
                {
                    if (string.IsNullOrWhiteSpace(req.NewAvatarBase64))
                    {
                        nextAvatarPath = "";
                    }
                    else
                    {
                        try
                        {
                            byte[] rawBytes = Convert.FromBase64String(req.NewAvatarBase64);
                            if (rawBytes.Length > 2 * 1024 * 1024)
                                return new UpdateProfileResponseDto { Success = false, Message = "Ảnh đại diện quá lớn (tối đa 2MB)!" };
                        }
                        catch
                        {
                            return new UpdateProfileResponseDto { Success = false, Message = "Ảnh đại diện không hợp lệ!" };
                        }

                        string savedFile = ServerCommon.SaveBase64ToImageFile(storageFolder, req.NewAvatarBase64, $"avatar_{req.UserId}");
                        if (string.IsNullOrEmpty(savedFile))
                            return new UpdateProfileResponseDto { Success = false, Message = "Không thể lưu ảnh đại diện!" };
                        nextAvatarPath = savedFile;
                    }
                }

                using (var upd = conn.CreateCommand())
                {
                    upd.CommandText = "UPDATE Users SET Username = @u, FullName = @fn, AvatarPath = @av WHERE UserID = @uid";
                    upd.Parameters.AddWithValue("@u", nextUsername);
                    upd.Parameters.AddWithValue("@fn", nextFullName);
                    upd.Parameters.AddWithValue("@av", string.IsNullOrEmpty(nextAvatarPath) ? DBNull.Value : nextAvatarPath);
                    upd.Parameters.AddWithValue("@uid", req.UserId);
                    upd.ExecuteNonQuery();
                }

                if (req.UpdateAvatar && !string.IsNullOrEmpty(currentAvatarPath) &&
                    !string.Equals(currentAvatarPath, nextAvatarPath, StringComparison.OrdinalIgnoreCase))
                {
                    ServerCommon.DeleteImageFileIfExists(storageFolder, currentAvatarPath);
                }

                return new UpdateProfileResponseDto
                {
                    Success = true,
                    Message = "Đã cập nhật hồ sơ thành công!",
                    UserId = req.UserId,
                    Username = nextUsername,
                    FullName = nextFullName,
                    AvatarBase64 = string.IsNullOrEmpty(nextAvatarPath) ? "" : ServerCommon.ReadImageFileAsBase64(storageFolder, nextAvatarPath)
                };
            }
        }

        public bool DeletePost(DeletePostRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            lock (writeLock)
            {
                using var conn = OpenConnection();
                string imgPath = "";
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT IFNULL(ImagePath, '') FROM ExpensePosts WHERE PostID = @pid AND UserID = @uid";
                    chk.Parameters.AddWithValue("@pid", req.PostId);
                    chk.Parameters.AddWithValue("@uid", req.UserId);
                    object? val = chk.ExecuteScalar();
                    if (val == null || val == DBNull.Value) return false;
                    imgPath = val.ToString() ?? "";
                }

                var proofPaths = new List<string>();
                using (var pCmd = conn.CreateCommand())
                {
                    pCmd.CommandText = "SELECT IFNULL(ProofImagePath, '') FROM SplitBills WHERE PostID = @pid AND IFNULL(ProofImagePath, '') <> ''";
                    pCmd.Parameters.AddWithValue("@pid", req.PostId);
                    using var r = pCmd.ExecuteReader();
                    while (r.Read()) proofPaths.Add(r.GetString(0));
                }

                using var tx = conn.BeginTransaction();
                foreach (string sql in new[]
                {
                    "DELETE FROM PostLikes WHERE PostID = @pid",
                    "DELETE FROM PostTags WHERE PostID = @pid",
                    "DELETE FROM SplitBills WHERE PostID = @pid",
                    "DELETE FROM ExpenseItems WHERE PostID = @pid",
                    "DELETE FROM ExpensePosts WHERE PostID = @pid AND UserID = @uid"
                })
                {
                    using var del = conn.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = sql;
                    del.Parameters.AddWithValue("@pid", req.PostId);
                    del.Parameters.AddWithValue("@uid", req.UserId);
                    del.ExecuteNonQuery();
                }
                tx.Commit();

                if (!string.IsNullOrEmpty(imgPath))
                    ServerCommon.DeleteImageFileIfExists(storageFolder, imgPath);
                foreach (string proof in proofPaths)
                    ServerCommon.DeleteImageFileIfExists(storageFolder, proof);
                return true;
            }
        }

        public void ResetUserExpenses(ResetExpenseRequestDto? req)
        {
            if (req == null || req.UserId <= 0) return;
            lock (writeLock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE Users SET ExpenseResetAt = @now WHERE UserID = @uid";
                cmd.Parameters.AddWithValue("@now", ServerCommon.NowVn().ToString("yyyy-MM-dd HH:mm:ss.fff"));
                cmd.Parameters.AddWithValue("@uid", req.UserId);
                cmd.ExecuteNonQuery();
            }
        }

        private static DateTime ParseStoredDate(string? raw)
        {
            if (!string.IsNullOrWhiteSpace(raw) && DateTime.TryParse(raw, out DateTime dt))
                return dt;
            return ServerCommon.NowVn();
        }
    }
}
