using System.Data.SqlClient;
using PocketLog.Shared;

namespace PocketLog.Server.Linux
{
    /// <summary>
    /// Kho dữ liệu SQL Server (dùng khi đặt biến môi trường POCKETLOG_DB_CONN trỏ vào Azure SQL hoặc Docker MSSQL).
    /// </summary>
    public sealed class SqlServerPocketLogStore : IPocketLogStore
    {
        private readonly string dbConnStr;
        private readonly string storageFolder;

        public string BackendDescription => "SQL Server (POCKETLOG_DB_CONN)";

        public SqlServerPocketLogStore(string dbConnStr, string storageFolder)
        {
            this.dbConnStr = dbConnStr;
            this.storageFolder = storageFolder;
            Directory.CreateDirectory(storageFolder);
        }

        public void EnsureDatabaseSetup()
        {
            try
            {
                var builder = new SqlConnectionStringBuilder(dbConnStr);
                string targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "PocketLogDB" : builder.InitialCatalog;
                builder.InitialCatalog = "master";
                using var masterConn = new SqlConnection(builder.ConnectionString);
                masterConn.Open();
                using var mkCmd = new SqlCommand($"IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = N'{targetDb.Replace("'", "''")}') CREATE DATABASE [{targetDb}];", masterConn);
                mkCmd.ExecuteNonQuery();
            }
            catch
            {
                // Trên Azure SQL Database Free Tier, database đã được tạo sẵn trên Portal
            }

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            string schemaSql = @"
IF OBJECT_ID('dbo.Users', 'U') IS NULL
BEGIN
    CREATE TABLE Users (
        UserID INT IDENTITY(1,1) PRIMARY KEY,
        Username NVARCHAR(50) NOT NULL UNIQUE,
        PasswordHash NVARCHAR(255) NOT NULL,
        FullName NVARCHAR(100) NOT NULL,
        MonthlyBudget INT DEFAULT 0,
        AvatarPath NVARCHAR(255) NULL,
        ExpenseResetAt DATETIME2 NULL
    );
    CREATE TABLE Friendships (
        FriendshipID INT IDENTITY(1,1) PRIMARY KEY,
        RequesterID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        AddresseeID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        Status NVARCHAR(20) DEFAULT 'Accepted',
        CreatedAt DATETIME DEFAULT GETDATE()
    );
    CREATE TABLE ExpenseGroups (
        GroupID INT IDENTITY(1,1) PRIMARY KEY,
        CreatedBy INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        GroupName NVARCHAR(100) NOT NULL,
        CreatedAt DATETIME DEFAULT GETDATE()
    );
    CREATE TABLE GroupMembers (
        GroupID INT NOT NULL FOREIGN KEY REFERENCES ExpenseGroups(GroupID),
        UserID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        JoinedAt DATETIME DEFAULT GETDATE(),
        PRIMARY KEY (GroupID, UserID)
    );
    CREATE TABLE ExpensePosts (
        PostID INT IDENTITY(1,1) PRIMARY KEY,
        UserID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        GroupID INT NULL FOREIGN KEY REFERENCES ExpenseGroups(GroupID),
        ImagePath NVARCHAR(255) NOT NULL,
        Caption NVARCHAR(255),
        IsPublicToFriends BIT DEFAULT 1,
        IsExpenseTracked BIT DEFAULT 1,
        TotalAmount INT DEFAULT 0,
        CreatedAt DATETIME DEFAULT GETDATE()
    );
    CREATE TABLE ExpenseItems (
        ItemID INT IDENTITY(1,1) PRIMARY KEY,
        PostID INT NOT NULL FOREIGN KEY REFERENCES ExpensePosts(PostID),
        ItemName NVARCHAR(100) NOT NULL,
        Amount INT NOT NULL,
        Category NVARCHAR(50) NOT NULL,
        PosX FLOAT DEFAULT 0.5,
        PosY FLOAT DEFAULT 0.5
    );
    CREATE TABLE SplitBills (
        SplitID INT IDENTITY(1,1) PRIMARY KEY,
        PostID INT NOT NULL FOREIGN KEY REFERENCES ExpensePosts(PostID),
        DebtorID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        AmountOwed INT NOT NULL,
        IsPaid BIT DEFAULT 0,
        ProofImagePath NVARCHAR(255) NULL,
        StatusNote NVARCHAR(255) DEFAULT N'Chưa đính kèm ảnh chuyển khoản',
        PaidAt DATETIME NULL,
        CreatedAt DATETIME DEFAULT GETDATE()
    );
END

IF OBJECT_ID('dbo.Users', 'U') IS NOT NULL AND COL_LENGTH('dbo.Users', 'AvatarPath') IS NULL
BEGIN
    ALTER TABLE Users ADD AvatarPath NVARCHAR(255) NULL;
END

IF OBJECT_ID('dbo.Users', 'U') IS NOT NULL AND COL_LENGTH('dbo.Users', 'ExpenseResetAt') IS NULL
BEGIN
    ALTER TABLE Users ADD ExpenseResetAt DATETIME2 NULL;
END

IF OBJECT_ID('dbo.UserCategoryBudgets', 'U') IS NULL
BEGIN
    CREATE TABLE UserCategoryBudgets (
        UserID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        Category NVARCHAR(50) NOT NULL,
        BudgetLimit INT NOT NULL,
        PRIMARY KEY (UserID, Category)
    );
END
IF OBJECT_ID('dbo.PostLikes', 'U') IS NULL
BEGIN
    CREATE TABLE PostLikes (
        PostID INT NOT NULL FOREIGN KEY REFERENCES ExpensePosts(PostID),
        UserID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        CreatedAt DATETIME DEFAULT GETDATE(),
        PRIMARY KEY (PostID, UserID)
    );
END
IF OBJECT_ID('dbo.DirectMessages', 'U') IS NULL
BEGIN
    CREATE TABLE DirectMessages (
        MessageID INT IDENTITY(1,1) PRIMARY KEY,
        SenderID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        ReceiverID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        Content NVARCHAR(2000) NOT NULL,
        IsRead BIT DEFAULT 0,
        CreatedAt DATETIME DEFAULT GETDATE()
    );
END
IF OBJECT_ID('dbo.PostTags', 'U') IS NULL
BEGIN
    CREATE TABLE PostTags (
        PostID INT NOT NULL FOREIGN KEY REFERENCES ExpensePosts(PostID),
        UserID INT NOT NULL FOREIGN KEY REFERENCES Users(UserID),
        PRIMARY KEY (PostID, UserID)
    );
END";
            using var cmd = new SqlCommand(schemaSql, conn);
            cmd.ExecuteNonQuery();
        }

        public LoginResponseDto HandleLogin(LoginRequestDto? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Username))
                return new LoginResponseDto { Success = false, Message = "Tên tài khoản không được để trống!" };
            if (string.IsNullOrWhiteSpace(req.Password))
                return new LoginResponseDto { Success = false, Message = "Vui lòng nhập mật khẩu!" };

            string rawInput = req.Username.Trim().TrimStart('@');
            string cleanUsername = rawInput.ToLower().Replace(" ", "");
            string passInput = req.Password.Trim();

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();

            if (req.IsRegister)
            {
                using (var chkCmd = new SqlCommand("SELECT COUNT(1) FROM Users WHERE LOWER(Username) = @u", conn))
                {
                    chkCmd.Parameters.AddWithValue("@u", cleanUsername);
                    if (Convert.ToInt32(chkCmd.ExecuteScalar()) > 0)
                        return new LoginResponseDto { Success = false, Message = "ID người dùng này đã tồn tại! Vui lòng chọn ID khác hoặc Đăng nhập." };
                }

                int initBudget = req.InitialBudget >= 0 ? req.InitialBudget : 0;
                string displayFullName = string.IsNullOrWhiteSpace(req.FullName) ? rawInput : req.FullName.Trim();
                string passHash = ServerCommon.HashPassword(passInput);

                using var cmdNew = new SqlCommand(@"INSERT INTO Users (Username, PasswordHash, FullName, MonthlyBudget)
                                                    VALUES (@u, @p, @fn, @mb);
                                                    SELECT SCOPE_IDENTITY();", conn);
                cmdNew.Parameters.AddWithValue("@u", cleanUsername);
                cmdNew.Parameters.AddWithValue("@p", passHash);
                cmdNew.Parameters.AddWithValue("@fn", displayFullName);
                cmdNew.Parameters.AddWithValue("@mb", initBudget);
                int newId = Convert.ToInt32(cmdNew.ExecuteScalar());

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
                string sql = @"SELECT TOP 1 UserID, Username, FullName, ISNULL(MonthlyBudget, 0), PasswordHash, ISNULL(AvatarPath, '')
                               FROM Users
                               WHERE LOWER(Username) = @u OR LOWER(Username) = @raw
                               ORDER BY CASE WHEN LOWER(Username) = @u THEN 0 ELSE 1 END, UserID";
                using var cmd = new SqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@u", cleanUsername);
                cmd.Parameters.AddWithValue("@raw", rawInput.ToLower());
                int uid;
                string uname;
                string fname;
                int budget;
                string storedHash;
                string avatarPath;
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read())
                        return new LoginResponseDto { Success = false, Message = "Tài khoản chưa tồn tại! Hãy chuyển sang tab Tạo tài khoản mới." };

                    uid = r.GetInt32(0);
                    uname = r.GetString(1);
                    fname = r.GetString(2).Replace(" (Bạn)", "").Trim();
                    budget = r.GetInt32(3);
                    storedHash = r.GetString(4);
                    avatarPath = r.IsDBNull(5) ? "" : r.GetString(5);
                }

                if (!ServerCommon.VerifyPassword(passInput, storedHash, out bool needsRehash))
                    return new LoginResponseDto { Success = false, Message = "Mật khẩu không chính xác! Vui lòng kiểm tra lại." };

                if (needsRehash)
                {
                    try
                    {
                        using var rehashCmd = new SqlCommand("UPDATE Users SET PasswordHash = @ph WHERE UserID = @uid", conn);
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

        public SyncDataResponseDto BuildSyncDataForUser(int userId, HashSet<int> onlineUserIds)
        {
            var res = new SyncDataResponseDto { MonthlyBudget = 0 };
            var userAvatarCache = new Dictionary<int, string>();
            string ResolveAvatarBase64(int uid, string? avatarPath)
            {
                if (userAvatarCache.TryGetValue(uid, out string? cached))
                    return cached;
                string b64 = ServerCommon.ReadImageFileAsBase64(storageFolder, avatarPath);
                userAvatarCache[uid] = b64;
                return b64;
            }

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            DateTime nowVn = ServerCommon.NowVn();
            res.CurrentMonthLabel = $"Tháng {nowVn.Month}/{nowVn.Year}";
            DateTime? expenseResetDt = null;

            using (var cmdB = new SqlCommand("SELECT Username, FullName, ISNULL(MonthlyBudget, 0), ISNULL(AvatarPath, ''), ExpenseResetAt FROM Users WHERE UserID = @uid", conn))
            {
                cmdB.Parameters.AddWithValue("@uid", userId);
                using var r = cmdB.ExecuteReader();
                if (r.Read())
                {
                    res.MyUsername = r.IsDBNull(0) ? "" : r.GetString(0);
                    res.MyFullName = (r.IsDBNull(1) ? "" : r.GetString(1)).Replace(" (Bạn)", "").Trim();
                    res.MonthlyBudget = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                    res.MyAvatarBase64 = ResolveAvatarBase64(userId, r.IsDBNull(3) ? "" : r.GetString(3));
                    if (!r.IsDBNull(4))
                    {
                        expenseResetDt = r.GetDateTime(4);
                        res.ExpenseResetAt = expenseResetDt.Value.ToString("HH:mm dd/MM/yyyy");
                    }
                }
            }

            using (var cmdCB = new SqlCommand("SELECT Category, BudgetLimit FROM UserCategoryBudgets WHERE UserID = @uid", conn))
            {
                cmdCB.Parameters.AddWithValue("@uid", userId);
                using var r = cmdCB.ExecuteReader();
                while (r.Read()) res.CategoryBudgets[r.GetString(0)] = r.GetInt32(1);
            }
            res.MonthlyBudget = res.CategoryBudgets.Values.Where(v => v > 0).Sum();
            res.MonthlyBudget = res.CategoryBudgets.Values.Where(v => v > 0).Sum();

            var friendIds = new HashSet<int>();
            var outgoingPendingIds = new HashSet<int>();
            var incomingPendingDates = new Dictionary<int, string>();
            using (var cmdF = new SqlCommand(@"SELECT RequesterID, AddresseeID, Status, CreatedAt FROM Friendships
                                               WHERE RequesterID = @uid OR AddresseeID = @uid", conn))
            {
                cmdF.Parameters.AddWithValue("@uid", userId);
                using var r = cmdF.ExecuteReader();
                while (r.Read())
                {
                    int reqId = r.GetInt32(0);
                    int addId = r.GetInt32(1);
                    string status = r["Status"]?.ToString() ?? "Accepted";
                    DateTime dt = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : ServerCommon.NowVn();
                    if (string.Equals(status, "Accepted", StringComparison.OrdinalIgnoreCase))
                        friendIds.Add(reqId == userId ? addId : reqId);
                    else if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
                    {
                        if (reqId == userId) outgoingPendingIds.Add(addId);
                        else incomingPendingDates[reqId] = dt.ToString("HH:mm dd/MM");
                    }
                }
            }

            using (var cmdU = new SqlCommand("SELECT UserID, Username, FullName, ISNULL(AvatarPath, '') FROM Users WHERE UserID <> @uid ORDER BY FullName ASC", conn))
            {
                cmdU.Parameters.AddWithValue("@uid", userId);
                using var r = cmdU.ExecuteReader();
                while (r.Read())
                {
                    int uid = r.GetInt32(0);
                    string uname = r["Username"]?.ToString() ?? "";
                    string fname = (r["FullName"]?.ToString() ?? uname).Replace(" (Bạn)", "").Trim();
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
                    if (friendIds.Contains(uid)) res.MyFriends.Add(dto);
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

            using (var cmdP = new SqlCommand(@"SELECT p.PostID, p.UserID, u.FullName, p.ImagePath, p.Caption, p.IsExpenseTracked, p.TotalAmount, p.CreatedAt,
                                                      i.ItemName, i.Category, ISNULL(u.AvatarPath, '')
                                               FROM ExpensePosts p
                                               INNER JOIN Users u ON p.UserID = u.UserID
                                               LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                               ORDER BY p.PostID DESC", conn))
            using (var r = cmdP.ExecuteReader())
            {
                while (r.Read())
                {
                    int authorId = r.GetInt32(1);
                    if (authorId != userId && !friendIds.Contains(authorId)) continue;

                    int postId = r.GetInt32(0);
                    string imgPath = r["ImagePath"]?.ToString() ?? "";
                    DateTime createdAt = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : ServerCommon.NowVn();
                    string authorName = (r["FullName"]?.ToString() ?? "").Replace(" (Bạn)", "").Trim();
                    string authorAvatarB64 = ResolveAvatarBase64(authorId, r.IsDBNull(10) ? "" : r.GetString(10));

                    bool inCycle = createdAt.Year == nowVn.Year && createdAt.Month == nowVn.Month &&
                                   (!expenseResetDt.HasValue || createdAt > expenseResetDt.Value);

                    res.Posts.Add(new PostDto
                    {
                        PostId = postId,
                        AuthorId = authorId,
                        AuthorName = authorName,
                        AuthorAvatarBase64 = authorAvatarB64,
                        IsAuthorOnline = onlineUserIds.Contains(authorId),
                        ImageBase64 = ServerCommon.ReadImageFileAsBase64(storageFolder, imgPath),
                        CaptionInside = r["Caption"]?.ToString() ?? "",
                        HasTag = r["IsExpenseTracked"] != DBNull.Value && Convert.ToBoolean(r["IsExpenseTracked"]),
                        Amount = r["TotalAmount"] != DBNull.Value ? Convert.ToInt32(r["TotalAmount"]) : 0,
                        Time = createdAt.ToString("HH:mm dd/MM"),
                        NoteTop = r["ItemName"]?.ToString() ?? "",
                        Category = r["Category"]?.ToString() ?? "🍜 Đồ ăn/Thức uống",
                        CountsInCurrentCycle = inCycle
                    });
                }
            }

            foreach (var post in res.Posts)
            {
                using (var cmdT = new SqlCommand(@"SELECT DISTINCT u.UserID, u.FullName
                                                   FROM (
                                                       SELECT UserID FROM PostTags WHERE PostID = @pid
                                                       UNION
                                                       SELECT DebtorID AS UserID FROM SplitBills WHERE PostID = @pid
                                                   ) t
                                                   INNER JOIN Users u ON t.UserID = u.UserID", conn))
                {
                    cmdT.Parameters.AddWithValue("@pid", post.PostId);
                    using var r = cmdT.ExecuteReader();
                    while (r.Read()) post.TaggedFriends.Add(r.GetString(1).Replace(" (Bạn)", "").Trim());
                }
                using (var cmdL = new SqlCommand(@"SELECT l.UserID, u.FullName FROM PostLikes l
                                                   INNER JOIN Users u ON l.UserID = u.UserID
                                                   WHERE l.PostID = @pid ORDER BY l.CreatedAt ASC", conn))
                {
                    cmdL.Parameters.AddWithValue("@pid", post.PostId);
                    using var r = cmdL.ExecuteReader();
                    while (r.Read())
                    {
                        int likerId = r.GetInt32(0);
                        post.LikedByNames.Add(r.GetString(1).Replace(" (Bạn)", "").Trim());
                        if (likerId == userId) post.IsLikedByMe = true;
                    }
                    post.LikeCount = post.LikedByNames.Count;
                }
            }

            using (var cmdS = new SqlCommand(@"SELECT s.SplitID, s.PostID, p.UserID AS CreditorID, uCred.FullName AS CreditorName,
                                                      s.DebtorID, uDebt.FullName AS DebtorName,
                                                      ISNULL(i.ItemName, p.Caption) AS Title, ISNULL(i.Category, N'🍜 Đồ ăn/Thức uống') AS Category,
                                                      p.TotalAmount, s.AmountOwed, s.IsPaid, s.ProofImagePath, s.StatusNote, s.CreatedAt
                                               FROM SplitBills s
                                               INNER JOIN ExpensePosts p ON s.PostID = p.PostID
                                               INNER JOIN Users uCred ON p.UserID = uCred.UserID
                                               INNER JOIN Users uDebt ON s.DebtorID = uDebt.UserID
                                               LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                               WHERE s.DebtorID = @uid OR p.UserID = @uid
                                               ORDER BY s.SplitID DESC", conn))
            {
                cmdS.Parameters.AddWithValue("@uid", userId);
                using var r = cmdS.ExecuteReader();
                while (r.Read())
                {
                    string proofPath = r["ProofImagePath"] == DBNull.Value ? "" : r["ProofImagePath"].ToString()!;
                    DateTime created = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : ServerCommon.NowVn();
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
                        IsPaid = r.GetBoolean(10),
                        IsSentProof = !string.IsNullOrEmpty(proofPath),
                        ProofImageBase64 = ServerCommon.ReadImageFileAsBase64(storageFolder, proofPath),
                        StatusNote = r["StatusNote"]?.ToString() ?? "",
                        Time = created.ToString("HH:mm dd/MM"),
                        CountsInCurrentCycle = inCycle
                    });
                }
            }

            using (var cmdM = new SqlCommand(@"SELECT TOP 250 m.MessageID, m.SenderID, u.FullName, m.ReceiverID, m.Content, m.IsRead, m.CreatedAt
                                               FROM DirectMessages m
                                               INNER JOIN Users u ON m.SenderID = u.UserID
                                               WHERE m.SenderID = @uid OR m.ReceiverID = @uid
                                               ORDER BY m.MessageID DESC", conn))
            {
                cmdM.Parameters.AddWithValue("@uid", userId);
                using var r = cmdM.ExecuteReader();
                while (r.Read())
                {
                    DateTime created = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : ServerCommon.NowVn();
                    res.Messages.Add(new ChatMessageDto
                    {
                        MessageId = r.GetInt32(0),
                        SenderId = r.GetInt32(1),
                        SenderName = r.GetString(2).Replace(" (Bạn)", "").Trim(),
                        ReceiverId = r.GetInt32(3),
                        Content = r["Content"]?.ToString() ?? "",
                        IsRead = r.GetBoolean(5),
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
            DateTime nowVn = ServerCommon.NowVn();
            int safeAmount = dto.HasTag ? Math.Max(0, dto.Amount) : 0;

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            int newPostId;
            using (var cmd = new SqlCommand(@"INSERT INTO ExpensePosts (UserID, ImagePath, Caption, IsPublicToFriends, IsExpenseTracked, TotalAmount, CreatedAt)
                                              VALUES (@uid, @img, @cap, 1, @tracked, @amt, @now);
                                              SELECT SCOPE_IDENTITY();", conn))
            {
                cmd.Parameters.AddWithValue("@uid", dto.AuthorId);
                cmd.Parameters.AddWithValue("@img", savedFileName);
                cmd.Parameters.AddWithValue("@cap", dto.CaptionInside ?? "");
                cmd.Parameters.AddWithValue("@tracked", dto.HasTag ? 1 : 0);
                cmd.Parameters.AddWithValue("@amt", safeAmount);
                cmd.Parameters.AddWithValue("@now", nowVn);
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
                        using var cmdTag = new SqlCommand(@"IF NOT EXISTS (SELECT 1 FROM PostTags WHERE PostID = @pid AND UserID = @uid)
                                                            INSERT INTO PostTags (PostID, UserID) VALUES (@pid, @uid);", conn);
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
                            using var cmdS = new SqlCommand(@"INSERT INTO SplitBills (PostID, DebtorID, AmountOwed, IsPaid, StatusNote, CreatedAt)
                                                              VALUES (@pid, @did, @owed, 0, N'Chưa đính kèm ảnh chuyển khoản', @now)", conn);
                            cmdS.Parameters.AddWithValue("@pid", newPostId);
                            cmdS.Parameters.AddWithValue("@did", debtorId);
                            cmdS.Parameters.AddWithValue("@owed", share);
                            cmdS.Parameters.AddWithValue("@now", nowVn);
                            cmdS.ExecuteNonQuery();
                        }
                    }
                }
            }

            if (dto.HasTag && newPostId > 0)
            {
                using (var cmdI = new SqlCommand(@"INSERT INTO ExpenseItems (PostID, ItemName, Amount, Category, PosX, PosY)
                                                   VALUES (@pid, @name, @amt, @cat, 0.5, 0.5)", conn))
                {
                    cmdI.Parameters.AddWithValue("@pid", newPostId);
                    cmdI.Parameters.AddWithValue("@name", dto.NoteTop ?? "");
                    cmdI.Parameters.AddWithValue("@amt", safeAmount);
                    cmdI.Parameters.AddWithValue("@cat", dto.Category ?? "🍜 Đồ ăn/Thức uống");
                    cmdI.ExecuteNonQuery();
                }
            }
        }

        public AddFriendResponseDto AddFriend(AddFriendRequestDto? req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (req == null || string.IsNullOrEmpty(kw))
                return new AddFriendResponseDto { Success = false, Message = "Vui lòng nhập tên hoặc username cần kết bạn!" };

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            int? targetId = GetUserIdByName(conn, kw);
            if (!targetId.HasValue)
                return new AddFriendResponseDto { Success = false, Message = $"Không tìm thấy người dùng '{kw}' trên hệ thống!" };
            if (targetId.Value == req.RequesterId)
                return new AddFriendResponseDto { Success = false, Message = "Bạn không thể tự kết bạn với chính mình!" };

            int? existingSender = null;
            string? existingStatus = null;
            using (var chk = new SqlCommand(@"SELECT TOP 1 RequesterID, Status FROM Friendships
                                              WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)", conn))
            {
                chk.Parameters.AddWithValue("@r", req.RequesterId);
                chk.Parameters.AddWithValue("@a", targetId.Value);
                using var r = chk.ExecuteReader();
                if (r.Read())
                {
                    existingSender = r.GetInt32(0);
                    existingStatus = r["Status"]?.ToString() ?? "Accepted";
                }
            }

            if (existingSender.HasValue)
            {
                if (string.Equals(existingStatus, "Accepted", StringComparison.OrdinalIgnoreCase))
                    return new AddFriendResponseDto { Success = false, Message = $"Bạn đã kết nối bạn bè với '{kw}' trước đó rồi!" };
                if (existingSender.Value == targetId.Value)
                {
                    using var acc = new SqlCommand("UPDATE Friendships SET Status = 'Accepted' WHERE RequesterID = @t AND AddresseeID = @r", conn);
                    acc.Parameters.AddWithValue("@t", targetId.Value);
                    acc.Parameters.AddWithValue("@r", req.RequesterId);
                    acc.ExecuteNonQuery();
                    return new AddFriendResponseDto { Success = true, Message = $"✓ Bạn và '{kw}' đã trở thành bạn bè!" };
                }
                return new AddFriendResponseDto { Success = false, Message = $"Bạn đã gửi lời mời kết bạn tới '{kw}' rồi, đang chờ xác nhận!" };
            }

            using (var cmd = new SqlCommand("INSERT INTO Friendships (RequesterID, AddresseeID, Status, CreatedAt) VALUES (@r, @a, 'Pending', @now)", conn))
            {
                cmd.Parameters.AddWithValue("@r", req.RequesterId);
                cmd.Parameters.AddWithValue("@a", targetId.Value);
                cmd.Parameters.AddWithValue("@now", ServerCommon.NowVn());
                cmd.ExecuteNonQuery();
            }

            return new AddFriendResponseDto { Success = true, Message = $"✓ Đã gửi lời mời kết bạn tới '{kw}'!" };
        }

        public AddFriendResponseDto RespondFriendRequest(RespondFriendRequestDto? req)
        {
            if (req == null || req.RequesterId <= 0 || req.AddresseeId <= 0)
                return new AddFriendResponseDto { Success = false, Message = "Yêu cầu không hợp lệ!" };

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            string sql = req.Accept
                ? "UPDATE Friendships SET Status = 'Accepted' WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'"
                : "DELETE FROM Friendships WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'";
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@r", req.RequesterId);
            cmd.Parameters.AddWithValue("@a", req.AddresseeId);
            int affected = cmd.ExecuteNonQuery();
            return req.Accept
                ? new AddFriendResponseDto { Success = affected > 0, Message = affected > 0 ? "✓ Đã chấp nhận lời mời kết bạn!" : "Lời mời không còn tồn tại." }
                : new AddFriendResponseDto { Success = affected > 0, Message = affected > 0 ? "Đã từ chối lời mời kết bạn." : "Lời mời không còn tồn tại." };
        }

        public bool TogglePostLike(ToggleLikeRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using (var del = new SqlCommand("DELETE FROM PostLikes WHERE PostID = @pid AND UserID = @uid", conn))
            {
                del.Parameters.AddWithValue("@pid", req.PostId);
                del.Parameters.AddWithValue("@uid", req.UserId);
                if (del.ExecuteNonQuery() > 0) return false;
            }
            using (var ins = new SqlCommand("INSERT INTO PostLikes (PostID, UserID, CreatedAt) VALUES (@pid, @uid, @now)", conn))
            {
                ins.Parameters.AddWithValue("@pid", req.PostId);
                ins.Parameters.AddWithValue("@uid", req.UserId);
                ins.Parameters.AddWithValue("@now", ServerCommon.NowVn());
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

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            string senderName = "Bạn bè";
            using (var ucmd = new SqlCommand("SELECT FullName FROM Users WHERE UserID = @uid", conn))
            {
                ucmd.Parameters.AddWithValue("@uid", req.SenderId);
                object? v = ucmd.ExecuteScalar();
                if (v != null && v != DBNull.Value) senderName = v.ToString()!.Replace(" (Bạn)", "").Trim();
            }
            using var cmd = new SqlCommand(@"INSERT INTO DirectMessages (SenderID, ReceiverID, Content, IsRead, CreatedAt)
                                             OUTPUT INSERTED.MessageID
                                             VALUES (@sid, @rid, @c, 0, @now)", conn);
            cmd.Parameters.AddWithValue("@sid", req.SenderId);
            cmd.Parameters.AddWithValue("@rid", req.ReceiverId);
            cmd.Parameters.AddWithValue("@c", text);
            cmd.Parameters.AddWithValue("@now", now);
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

        public void MarkChatRead(MarkChatReadRequestDto? req)
        {
            if (req == null || req.UserId <= 0 || req.PeerId <= 0) return;
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE DirectMessages SET IsRead = 1 WHERE SenderID = @peer AND ReceiverID = @uid AND IsRead = 0", conn);
            cmd.Parameters.AddWithValue("@peer", req.PeerId);
            cmd.Parameters.AddWithValue("@uid", req.UserId);
            cmd.ExecuteNonQuery();
        }

        public AddFriendResponseDto RemoveFriend(AddFriendRequestDto? req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (req == null || string.IsNullOrEmpty(kw))
                return new AddFriendResponseDto { Success = false, Message = "Không xác định được bạn bè cần xóa!" };

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            int? targetId = GetUserIdByName(conn, kw);
            if (!targetId.HasValue)
                return new AddFriendResponseDto { Success = false, Message = $"Không tìm thấy người dùng '{kw}'!" };

            using var cmd = new SqlCommand(@"DELETE FROM Friendships
                                             WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)", conn);
            cmd.Parameters.AddWithValue("@r", req.RequesterId);
            cmd.Parameters.AddWithValue("@a", targetId.Value);
            if (cmd.ExecuteNonQuery() > 0)
                return new AddFriendResponseDto { Success = true, Message = $"Đã hủy kết bạn với '{kw}'." };

            return new AddFriendResponseDto { Success = false, Message = $"Bạn và '{kw}' hiện không phải bạn bè." };
        }

        public void SaveProofImage(UploadProofRequestDto req)
        {
            string fileName = ServerCommon.SaveBase64ToImageFile(storageFolder, req.ProofImageBase64, $"proof_{req.SplitId}");
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE SplitBills SET ProofImagePath = @path, StatusNote = @note WHERE SplitID = @sid", conn);
            cmd.Parameters.AddWithValue("@path", fileName);
            cmd.Parameters.AddWithValue("@note", $"Đã gửi ảnh bill lúc {ServerCommon.NowVn():HH:mm}");
            cmd.Parameters.AddWithValue("@sid", req.SplitId);
            cmd.ExecuteNonQuery();
        }

        public void VerifySplitBill(VerifyBillRequestDto req)
        {
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE SplitBills SET IsPaid = 1, PaidAt = @now, StatusNote = @note WHERE SplitID = @sid", conn);
            cmd.Parameters.AddWithValue("@now", ServerCommon.NowVn());
            cmd.Parameters.AddWithValue("@note", $"{req.VerifierName} đã xác nhận hoàn tất!");
            cmd.Parameters.AddWithValue("@sid", req.SplitId);
            cmd.ExecuteNonQuery();
        }

        public void UpdateUserBudget(UpdateBudgetRequestDto req)
        {
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE Users SET MonthlyBudget = @b WHERE UserID = @uid", conn);
            cmd.Parameters.AddWithValue("@b", Math.Max(0, req.NewMonthlyBudget));
            cmd.Parameters.AddWithValue("@uid", req.UserId);
            cmd.ExecuteNonQuery();
        }

        public void UpdateCategoryBudget(UpdateCategoryBudgetRequestDto? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Category) || req.NewLimit < 0) return;
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            if (req.NewLimit == 0)
            {
                using var del = new SqlCommand("DELETE FROM UserCategoryBudgets WHERE UserID = @uid AND Category = @cat", conn);
                del.Parameters.AddWithValue("@uid", req.UserId);
                del.Parameters.AddWithValue("@cat", req.Category);
                del.ExecuteNonQuery();
            }
            else
            {
                string upsertSql = @"
IF EXISTS (SELECT 1 FROM UserCategoryBudgets WHERE UserID = @uid AND Category = @cat)
    UPDATE UserCategoryBudgets SET BudgetLimit = @lim WHERE UserID = @uid AND Category = @cat;
ELSE
    INSERT INTO UserCategoryBudgets (UserID, Category, BudgetLimit) VALUES (@uid, @cat, @lim);";
                using var cmd = new SqlCommand(upsertSql, conn);
                cmd.Parameters.AddWithValue("@uid", req.UserId);
                cmd.Parameters.AddWithValue("@cat", req.Category);
                cmd.Parameters.AddWithValue("@lim", req.NewLimit);
                cmd.ExecuteNonQuery();
            }

            using var syncCmd = new SqlCommand("UPDATE Users SET MonthlyBudget = ISNULL((SELECT SUM(BudgetLimit) FROM UserCategoryBudgets WHERE UserID = @uid), 0) WHERE UserID = @uid", conn);
            syncCmd.Parameters.AddWithValue("@uid", req.UserId);
            syncCmd.ExecuteNonQuery();
        }

        public UpdateProfileResponseDto UpdateUserProfile(UpdateProfileRequestDto? req)
        {
            if (req == null || req.UserId <= 0)
                return new UpdateProfileResponseDto { Success = false, Message = "Phiên đăng nhập không hợp lệ!" };

            using var conn = new SqlConnection(dbConnStr);
            conn.Open();

            string currentUsername = "";
            string currentFullName = "";
            string currentAvatarPath = "";
            using (var getCmd = new SqlCommand("SELECT Username, FullName, ISNULL(AvatarPath, '') FROM Users WHERE UserID = @uid", conn))
            {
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

                using var chk = new SqlCommand("SELECT COUNT(1) FROM Users WHERE LOWER(Username) = @u AND UserID <> @uid", conn);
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

            using (var upd = new SqlCommand("UPDATE Users SET Username = @u, FullName = @fn, AvatarPath = @av WHERE UserID = @uid", conn))
            {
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

        public bool DeletePost(DeletePostRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            string imgPath = "";
            using (var chk = new SqlCommand("SELECT ImagePath FROM ExpensePosts WHERE PostID = @pid AND UserID = @uid", conn))
            {
                chk.Parameters.AddWithValue("@pid", req.PostId);
                chk.Parameters.AddWithValue("@uid", req.UserId);
                object? v = chk.ExecuteScalar();
                if (v == null || v == DBNull.Value) return false;
                imgPath = v.ToString() ?? "";
            }
            using (var del = new SqlCommand(@"DELETE FROM PostLikes WHERE PostID = @pid;
                                              DELETE FROM PostTags WHERE PostID = @pid;
                                              DELETE FROM SplitBills WHERE PostID = @pid;
                                              DELETE FROM ExpenseItems WHERE PostID = @pid;
                                              DELETE FROM ExpensePosts WHERE PostID = @pid AND UserID = @uid;", conn))
            {
                del.Parameters.AddWithValue("@pid", req.PostId);
                del.Parameters.AddWithValue("@uid", req.UserId);
                del.ExecuteNonQuery();
            }
            if (!string.IsNullOrEmpty(imgPath)) ServerCommon.DeleteImageFileIfExists(storageFolder, imgPath);
            return true;
        }

        public void ResetUserExpenses(ResetExpenseRequestDto? req)
        {
            if (req == null || req.UserId <= 0) return;
            using var conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE Users SET ExpenseResetAt = @now WHERE UserID = @uid", conn);
            cmd.Parameters.AddWithValue("@now", ServerCommon.NowVn());
            cmd.Parameters.AddWithValue("@uid", req.UserId);
            cmd.ExecuteNonQuery();
        }

        private static int? GetUserIdByName(SqlConnection conn, string nameOrHandle)
        {
            string clean = nameOrHandle.Trim().TrimStart('@').ToLower();
            string noSpace = clean.Replace(" ", "");
            string sql = @"SELECT TOP 1 UserID FROM Users
                           WHERE LOWER(FullName) = @n
                              OR LOWER(REPLACE(FullName, N' (Bạn)', '')) = @n
                              OR LOWER(Username) = @n
                              OR LOWER(Username) = @ns
                           ORDER BY CASE WHEN LOWER(Username) = @ns THEN 0
                                         WHEN LOWER(Username) = @n THEN 1
                                         ELSE 2 END, UserID";
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@n", clean);
            cmd.Parameters.AddWithValue("@ns", noSpace);
            object? val = cmd.ExecuteScalar();
            return val != null && val != DBNull.Value ? Convert.ToInt32(val) : null;
        }
    }
}
