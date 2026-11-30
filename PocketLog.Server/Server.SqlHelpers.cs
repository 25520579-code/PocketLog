using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PocketLog.Shared;

namespace PocketLog.Server
{
    public partial class Server
    {
        private static string HashPassword(string password) => PasswordSecurity.HashPassword(password);

        private static bool VerifyPassword(string inputPassword, string storedHash, out bool needsRehash) =>
            PasswordSecurity.VerifyPassword(inputPassword, storedHash, out needsRehash);

        private LoginResponseDto HandleLoginSql(LoginRequestDto req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Username))
            {
                return new LoginResponseDto { Success = false, Message = "Tên tài khoản không được để trống!" };
            }
            if (string.IsNullOrWhiteSpace(req.Password))
            {
                return new LoginResponseDto { Success = false, Message = "Vui lòng nhập mật khẩu!" };
            }

            string rawInput = req.Username.Trim().TrimStart('@');
            string cleanUsername = rawInput.ToLower().Replace(" ", "");
            string passInput = req.Password.Trim();

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();

                if (req.IsRegister)
                {
                    string checkSql = @"SELECT COUNT(1) FROM Users 
                                        WHERE LOWER(Username) = @u";
                    using (SqlCommand chkCmd = new SqlCommand(checkSql, conn))
                    {
                        chkCmd.Parameters.AddWithValue("@u", cleanUsername);
                        int exists = Convert.ToInt32(chkCmd.ExecuteScalar());
                        if (exists > 0)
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
                    string passHash = HashPassword(passInput);

                    string insertSql = @"INSERT INTO Users (Username, PasswordHash, FullName, MonthlyBudget)
                                         VALUES (@u, @p, @fn, @mb);
                                         SELECT SCOPE_IDENTITY();";
                    using (SqlCommand cmdNew = new SqlCommand(insertSql, conn))
                    {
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
                }
                else
                {
                    string sql = @"SELECT TOP 1 UserID, Username, FullName, ISNULL(MonthlyBudget, 0), PasswordHash, ISNULL(AvatarPath, '')
                                   FROM Users 
                                   WHERE LOWER(Username) = @u OR LOWER(Username) = @raw
                                   ORDER BY CASE WHEN LOWER(Username) = @u THEN 0 ELSE 1 END, UserID";
                    using (SqlCommand cmd = new SqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@u", cleanUsername);
                        cmd.Parameters.AddWithValue("@raw", rawInput.ToLower());
                        int uid;
                        string uname;
                        string fname;
                        int budget;
                        string storedHash;
                        string avatarPath;
                        using (SqlDataReader r = cmd.ExecuteReader())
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

                        if (!VerifyPassword(passInput, storedHash, out bool needsRehash))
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
                                using var rehashCmd = new SqlCommand("UPDATE Users SET PasswordHash = @ph WHERE UserID = @uid", conn);
                                rehashCmd.Parameters.AddWithValue("@ph", HashPassword(passInput));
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
                            AvatarBase64 = ReadImageFileAsBase64(avatarPath),
                            Message = "OK"
                        };
                    }
                }
            }
        }

        private SyncDataResponseDto BuildSyncDataForUser(int userId)
        {
            var res = new SyncDataResponseDto { MonthlyBudget = 3500000 };
            var onlineUserIds = connectedClients.Values.ToHashSet();
            var userAvatarCache = new Dictionary<int, string>();

            string ResolveAvatarBase64(int uid, string? avatarPath)
            {
                if (userAvatarCache.TryGetValue(uid, out string? cached))
                    return cached;
                string b64 = ReadImageFileAsBase64(avatarPath ?? "");
                userAvatarCache[uid] = b64;
                return b64;
            }

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                DateTime nowLocal = DateTime.Now;
                res.CurrentMonthLabel = $"Tháng {nowLocal.Month}/{nowLocal.Year}";
                DateTime? expenseResetDt = null;

                // 1. Lấy hồ sơ, tổng hạn mức tháng & hạn mức từng danh mục của user
                using (SqlCommand cmdB = new SqlCommand("SELECT Username, FullName, ISNULL(MonthlyBudget, 0), ISNULL(AvatarPath, ''), ExpenseResetAt FROM Users WHERE UserID = @uid", conn))
                {
                    cmdB.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdB.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            res.MyUsername = r.IsDBNull(0) ? "" : r.GetString(0);
                            res.MyFullName = (r.IsDBNull(1) ? "" : r.GetString(1)).Replace(" (Bạn)", "").Trim();
                            res.MonthlyBudget = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                            string myAvtPath = r.IsDBNull(3) ? "" : r.GetString(3);
                            res.MyAvatarBase64 = ResolveAvatarBase64(userId, myAvtPath);
                            if (!r.IsDBNull(4))
                            {
                                expenseResetDt = r.GetDateTime(4);
                                res.ExpenseResetAt = expenseResetDt.Value.ToString("HH:mm dd/MM/yyyy");
                            }
                        }
                    }
                }

                using (SqlCommand cmdCB = new SqlCommand("SELECT Category, BudgetLimit FROM UserCategoryBudgets WHERE UserID = @uid", conn))
                {
                    cmdCB.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdCB.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            res.CategoryBudgets[r.GetString(0)] = r.GetInt32(1);
                        }
                    }
                }

                // 2. Lấy danh sách ID bạn bè & lời mời kết bạn
                var friendIds = new HashSet<int>();
                var outgoingPendingIds = new HashSet<int>();
                var incomingPendingDates = new Dictionary<int, string>();
                string friendSql = @"SELECT RequesterID, AddresseeID, Status, CreatedAt FROM Friendships
                                     WHERE RequesterID = @uid OR AddresseeID = @uid";
                using (SqlCommand cmdF = new SqlCommand(friendSql, conn))
                {
                    cmdF.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdF.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int reqId = r.GetInt32(0);
                            int addId = r.GetInt32(1);
                            string status = r["Status"]?.ToString() ?? "Accepted";
                            DateTime created = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : DateTime.Now;
                            if (string.Equals(status, "Accepted", StringComparison.OrdinalIgnoreCase))
                            {
                                friendIds.Add(reqId == userId ? addId : reqId);
                            }
                            else if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
                            {
                                if (reqId == userId)
                                    outgoingPendingIds.Add(addId);
                                else
                                    incomingPendingDates[reqId] = created.ToString("HH:mm dd/MM");
                            }
                        }
                    }
                }

                // 3. Phân loại toàn bộ người dùng khác thành Bạn bè (MyFriends) & Gợi ý kết bạn (SuggestedUsers)
                string allOtherUsersSql = "SELECT UserID, Username, FullName, ISNULL(AvatarPath, '') FROM Users WHERE UserID <> @uid ORDER BY FullName ASC";
                using (SqlCommand cmdU = new SqlCommand(allOtherUsersSql, conn))
                {
                    cmdU.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdU.ExecuteReader())
                    {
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
                }

                // 4. Lấy bài đăng của bản thân hoặc bạn bè đã kết nối
                string postSql = @"SELECT p.PostID, p.UserID, u.FullName, p.ImagePath, p.Caption, p.IsExpenseTracked, p.TotalAmount, p.CreatedAt,
                                          i.ItemName, i.Category, ISNULL(u.AvatarPath, '')
                                   FROM ExpensePosts p
                                   INNER JOIN Users u ON p.UserID = u.UserID
                                   LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                   ORDER BY p.PostID DESC";
                using (SqlCommand cmdP = new SqlCommand(postSql, conn))
                using (SqlDataReader r = cmdP.ExecuteReader())
                {
                    while (r.Read())
                    {
                        int authorId = r.GetInt32(1);
                        if (authorId != userId && !friendIds.Contains(authorId))
                            continue;

                        int postId = r.GetInt32(0);
                        string imgPath = r["ImagePath"]?.ToString() ?? "";
                        DateTime createdAt = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : DateTime.Now;
                        string authorName = (r["FullName"]?.ToString() ?? "").Replace(" (Bạn)", "").Trim();
                        string authorAvatarB64 = ResolveAvatarBase64(authorId, r.IsDBNull(10) ? "" : r.GetString(10));

                        bool inCycle = createdAt.Year == nowLocal.Year && createdAt.Month == nowLocal.Month &&
                                       (!expenseResetDt.HasValue || createdAt > expenseResetDt.Value);

                        res.Posts.Add(new PostDto
                        {
                            PostId = postId,
                            AuthorId = authorId,
                            AuthorName = authorName,
                            AuthorAvatarBase64 = authorAvatarB64,
                            IsAuthorOnline = onlineUserIds.Contains(authorId),
                            ImageBase64 = ReadImageFileAsBase64(imgPath),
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
                    string tagSql = @"SELECT DISTINCT u.UserID, u.FullName
                                      FROM (
                                          SELECT UserID FROM PostTags WHERE PostID = @pid
                                          UNION
                                          SELECT DebtorID AS UserID FROM SplitBills WHERE PostID = @pid
                                      ) t
                                      INNER JOIN Users u ON t.UserID = u.UserID";
                    using (SqlCommand cmdT = new SqlCommand(tagSql, conn))
                    {
                        cmdT.Parameters.AddWithValue("@pid", post.PostId);
                        using (SqlDataReader r = cmdT.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                string taggedName = r.GetString(1).Replace(" (Bạn)", "").Trim();
                                post.TaggedFriends.Add(taggedName);
                            }
                        }
                    }

                    string likeSql = @"SELECT l.UserID, u.FullName FROM PostLikes l
                                       INNER JOIN Users u ON l.UserID = u.UserID
                                       WHERE l.PostID = @pid
                                       ORDER BY l.CreatedAt ASC";
                    using (SqlCommand cmdL = new SqlCommand(likeSql, conn))
                    {
                        cmdL.Parameters.AddWithValue("@pid", post.PostId);
                        using (SqlDataReader r = cmdL.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                int likerId = r.GetInt32(0);
                                string likerName = r.GetString(1).Replace(" (Bạn)", "").Trim();
                                post.LikedByNames.Add(likerName);
                                if (likerId == userId) post.IsLikedByMe = true;
                            }
                            post.LikeCount = post.LikedByNames.Count;
                        }
                    }
                }

                // 5. Lấy danh sách các khoản chia tiền liên quan đến user
                string splitSql = @"SELECT s.SplitID, s.PostID, p.UserID AS CreditorID, uCred.FullName AS CreditorName,
                                           s.DebtorID, uDebt.FullName AS DebtorName,
                                           ISNULL(i.ItemName, p.Caption) AS Title, ISNULL(i.Category, N'🍜 Đồ ăn/Thức uống') AS Category,
                                           p.TotalAmount, s.AmountOwed, s.IsPaid, s.ProofImagePath, s.StatusNote, s.CreatedAt
                                    FROM SplitBills s
                                    INNER JOIN ExpensePosts p ON s.PostID = p.PostID
                                    INNER JOIN Users uCred ON p.UserID = uCred.UserID
                                    INNER JOIN Users uDebt ON s.DebtorID = uDebt.UserID
                                    LEFT JOIN ExpenseItems i ON p.PostID = i.PostID
                                    WHERE s.DebtorID = @uid OR p.UserID = @uid
                                    ORDER BY s.SplitID DESC";
                using (SqlCommand cmdS = new SqlCommand(splitSql, conn))
                {
                    cmdS.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdS.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            string proofPath = r["ProofImagePath"] == DBNull.Value ? "" : r["ProofImagePath"].ToString()!;
                            DateTime created = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : DateTime.Now;
                            string credName = r.GetString(3).Replace(" (Bạn)", "").Trim();
                            string debtName = r.GetString(5).Replace(" (Bạn)", "").Trim();

                            bool inCycle = created.Year == nowLocal.Year && created.Month == nowLocal.Month &&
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
                                ProofImageBase64 = ReadImageFileAsBase64(proofPath),
                                StatusNote = r["StatusNote"]?.ToString() ?? "",
                                Time = created.ToString("HH:mm dd/MM"),
                                CountsInCurrentCycle = inCycle
                            });
                        }
                    }
                }

                // 6. Lấy 250 tin nhắn trực tiếp gần nhất liên quan đến user
                string chatSql = @"SELECT TOP 250 m.MessageID, m.SenderID, u.FullName, m.ReceiverID, m.Content, m.IsRead, m.CreatedAt
                                   FROM DirectMessages m
                                   INNER JOIN Users u ON m.SenderID = u.UserID
                                   WHERE m.SenderID = @uid OR m.ReceiverID = @uid
                                   ORDER BY m.MessageID DESC";
                using (SqlCommand cmdM = new SqlCommand(chatSql, conn))
                {
                    cmdM.Parameters.AddWithValue("@uid", userId);
                    using (SqlDataReader r = cmdM.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            DateTime created = r["CreatedAt"] != DBNull.Value ? Convert.ToDateTime(r["CreatedAt"]) : DateTime.Now;
                            res.Messages.Add(new ChatMessageDto
                            {
                                MessageId = r.GetInt32(0),
                                SenderId = r.GetInt32(1),
                                SenderName = (r["FullName"]?.ToString() ?? "Bạn bè").Replace(" (Bạn)", "").Trim(),
                                ReceiverId = r.GetInt32(3),
                                Content = r["Content"]?.ToString() ?? "",
                                IsRead = r["IsRead"] != DBNull.Value && Convert.ToBoolean(r["IsRead"]),
                                CreatedAt = created.ToString("HH:mm dd/MM")
                            });
                        }
                    }
                }
                res.Messages.Reverse();
            }

            return res;
        }

        private void SaveNewPostToSql(PostDto dto)
        {
            string savedFileName = SaveBase64ToImageFile(dto.ImageBase64, "post");
            int safeAmount = dto.HasTag ? Math.Max(0, dto.Amount) : 0;

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                string insertPost = @"INSERT INTO ExpensePosts (UserID, ImagePath, Caption, IsPublicToFriends, IsExpenseTracked, TotalAmount, CreatedAt)
                                      VALUES (@uid, @img, @cap, 1, @tracked, @amt, GETDATE());
                                      SELECT SCOPE_IDENTITY();";
                int newPostId;
                using (SqlCommand cmd = new SqlCommand(insertPost, conn))
                {
                    cmd.Parameters.AddWithValue("@uid", dto.AuthorId);
                    cmd.Parameters.AddWithValue("@img", savedFileName);
                    cmd.Parameters.AddWithValue("@cap", dto.CaptionInside);
                    cmd.Parameters.AddWithValue("@tracked", dto.HasTag ? 1 : 0);
                    cmd.Parameters.AddWithValue("@amt", safeAmount);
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
                            string insertTag = @"IF NOT EXISTS (SELECT 1 FROM PostTags WHERE PostID = @pid AND UserID = @uid)
                                                 INSERT INTO PostTags (PostID, UserID) VALUES (@pid, @uid);";
                            using (SqlCommand cmdTag = new SqlCommand(insertTag, conn))
                            {
                                cmdTag.Parameters.AddWithValue("@pid", newPostId);
                                cmdTag.Parameters.AddWithValue("@uid", taggedUid.Value);
                                cmdTag.ExecuteNonQuery();
                            }
                        }
                    }

                    if (dto.HasTag && safeAmount > 0 && taggedUserIds.Count > 0)
                    {
                        int share = safeAmount / (taggedUserIds.Count + 1);
                        if (share > 0)
                        {
                            foreach (int debtorId in taggedUserIds)
                            {
                                string insertSplit = @"INSERT INTO SplitBills (PostID, DebtorID, AmountOwed, IsPaid, StatusNote, CreatedAt)
                                                       VALUES (@pid, @did, @owed, 0, N'Chưa đính kèm ảnh chuyển khoản', GETDATE())";
                                using (SqlCommand cmdS = new SqlCommand(insertSplit, conn))
                                {
                                    cmdS.Parameters.AddWithValue("@pid", newPostId);
                                    cmdS.Parameters.AddWithValue("@did", debtorId);
                                    cmdS.Parameters.AddWithValue("@owed", share);
                                    cmdS.ExecuteNonQuery();
                                }
                            }
                        }
                    }
                }

                if (dto.HasTag && newPostId > 0)
                {
                    string insertItem = @"INSERT INTO ExpenseItems (PostID, ItemName, Amount, Category, PosX, PosY)
                                          VALUES (@pid, @name, @amt, @cat, 0.5, 0.5)";
                    using (SqlCommand cmdI = new SqlCommand(insertItem, conn))
                    {
                        cmdI.Parameters.AddWithValue("@pid", newPostId);
                        cmdI.Parameters.AddWithValue("@name", dto.NoteTop);
                        cmdI.Parameters.AddWithValue("@amt", safeAmount);
                        cmdI.Parameters.AddWithValue("@cat", dto.Category);
                        cmdI.ExecuteNonQuery();
                    }
                }
            }
        }

        private AddFriendResponseDto AddFriendInSql(AddFriendRequestDto req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (string.IsNullOrEmpty(kw))
            {
                return new AddFriendResponseDto { Success = false, Message = "Vui lòng nhập tên hoặc username cần kết bạn!" };
            }

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                int? targetId = GetUserIdByName(conn, kw);
                if (!targetId.HasValue)
                {
                    return new AddFriendResponseDto
                    {
                        Success = false,
                        Message = $"Không tìm thấy người dùng '{kw}' trên hệ thống!"
                    };
                }

                if (targetId.Value == req!.RequesterId)
                {
                    return new AddFriendResponseDto
                    {
                        Success = false,
                        Message = "Bạn không thể tự kết bạn với chính mình!"
                    };
                }

                int? existingSender = null;
                string? existingStatus = null;
                string existsSql = @"SELECT TOP 1 RequesterID, Status FROM Friendships
                                     WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)";
                using (SqlCommand chk = new SqlCommand(existsSql, conn))
                {
                    chk.Parameters.AddWithValue("@r", req.RequesterId);
                    chk.Parameters.AddWithValue("@a", targetId.Value);
                    using (SqlDataReader r = chk.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            existingSender = r.GetInt32(0);
                            existingStatus = r["Status"]?.ToString() ?? "Accepted";
                        }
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

                string insertSql = "INSERT INTO Friendships (RequesterID, AddresseeID, Status, CreatedAt) VALUES (@r, @a, 'Pending', GETDATE())";
                using (SqlCommand cmd = new SqlCommand(insertSql, conn))
                {
                    cmd.Parameters.AddWithValue("@r", req.RequesterId);
                    cmd.Parameters.AddWithValue("@a", targetId.Value);
                    cmd.ExecuteNonQuery();
                }

                return new AddFriendResponseDto
                {
                    Success = true,
                    Message = $"✓ Đã gửi lời mời kết bạn tới '{kw}'!"
                };
            }
        }

        private AddFriendResponseDto RespondFriendRequestInSql(RespondFriendRequestDto? req)
        {
            if (req == null || req.RequesterId <= 0 || req.AddresseeId <= 0)
                return new AddFriendResponseDto { Success = false, Message = "Yêu cầu không hợp lệ!" };

            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            string sql = req.Accept
                ? "UPDATE Friendships SET Status = 'Accepted' WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'"
                : "DELETE FROM Friendships WHERE RequesterID = @r AND AddresseeID = @a AND Status = 'Pending'";
            using SqlCommand cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@r", req.RequesterId);
            cmd.Parameters.AddWithValue("@a", req.AddresseeId);
            int affected = cmd.ExecuteNonQuery();
            return req.Accept
                ? new AddFriendResponseDto { Success = affected > 0, Message = affected > 0 ? "✓ Đã chấp nhận lời mời kết bạn!" : "Lời mời không còn tồn tại." }
                : new AddFriendResponseDto { Success = affected > 0, Message = affected > 0 ? "Đã từ chối lời mời kết bạn." : "Lời mời không còn tồn tại." };
        }

        private bool TogglePostLikeInSql(ToggleLikeRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            using (var del = new SqlCommand("DELETE FROM PostLikes WHERE PostID = @pid AND UserID = @uid", conn))
            {
                del.Parameters.AddWithValue("@pid", req.PostId);
                del.Parameters.AddWithValue("@uid", req.UserId);
                if (del.ExecuteNonQuery() > 0) return false;
            }
            using (var ins = new SqlCommand("INSERT INTO PostLikes (PostID, UserID, CreatedAt) VALUES (@pid, @uid, GETDATE())", conn))
            {
                ins.Parameters.AddWithValue("@pid", req.PostId);
                ins.Parameters.AddWithValue("@uid", req.UserId);
                ins.ExecuteNonQuery();
                return true;
            }
        }

        private ChatMessageDto? SaveChatMessageToSql(SendChatRequestDto? req)
        {
            string text = (req?.Content ?? "").Trim();
            if (req == null || req.SenderId <= 0 || req.ReceiverId <= 0 || req.SenderId == req.ReceiverId || string.IsNullOrEmpty(text))
                return null;
            if (text.Length > 2000) text = text[..2000];

            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            string senderName = "Bạn bè";
            using (var ucmd = new SqlCommand("SELECT FullName FROM Users WHERE UserID = @uid", conn))
            {
                ucmd.Parameters.AddWithValue("@uid", req.SenderId);
                object? v = ucmd.ExecuteScalar();
                if (v != null && v != DBNull.Value) senderName = v.ToString()!.Replace(" (Bạn)", "").Trim();
            }
            using var cmd = new SqlCommand(@"INSERT INTO DirectMessages (SenderID, ReceiverID, Content, IsRead, CreatedAt)
                                             OUTPUT INSERTED.MessageID, INSERTED.CreatedAt
                                             VALUES (@sid, @rid, @c, 0, GETDATE())", conn);
            cmd.Parameters.AddWithValue("@sid", req.SenderId);
            cmd.Parameters.AddWithValue("@rid", req.ReceiverId);
            cmd.Parameters.AddWithValue("@c", text);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            int msgId = r.GetInt32(0);
            DateTime createdAt = r.GetDateTime(1);
            return new ChatMessageDto
            {
                MessageId = msgId,
                SenderId = req.SenderId,
                SenderName = senderName,
                ReceiverId = req.ReceiverId,
                Content = text,
                IsRead = false,
                CreatedAt = createdAt.ToString("HH:mm dd/MM")
            };
        }

        private void MarkChatReadInSql(MarkChatReadRequestDto? req)
        {
            if (req == null || req.UserId <= 0 || req.PeerId <= 0) return;
            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand(@"UPDATE DirectMessages SET IsRead = 1
                                             WHERE SenderID = @peer AND ReceiverID = @me AND IsRead = 0", conn);
            cmd.Parameters.AddWithValue("@peer", req.PeerId);
            cmd.Parameters.AddWithValue("@me", req.UserId);
            cmd.ExecuteNonQuery();
        }

        private AddFriendResponseDto RemoveFriendInSql(AddFriendRequestDto req)
        {
            string kw = (req?.TargetKeyword ?? "").Trim().TrimStart('@');
            if (string.IsNullOrEmpty(kw))
            {
                return new AddFriendResponseDto { Success = false, Message = "Không xác định được bạn bè cần xóa!" };
            }

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                int? targetId = GetUserIdByName(conn, kw);
                if (!targetId.HasValue)
                {
                    return new AddFriendResponseDto { Success = false, Message = $"Không tìm thấy người dùng '{kw}'!" };
                }

                string deleteSql = @"DELETE FROM Friendships 
                                     WHERE (RequesterID = @r AND AddresseeID = @a) OR (RequesterID = @a AND AddresseeID = @r)";
                using (SqlCommand cmd = new SqlCommand(deleteSql, conn))
                {
                    cmd.Parameters.AddWithValue("@r", req!.RequesterId);
                    cmd.Parameters.AddWithValue("@a", targetId.Value);
                    int affected = cmd.ExecuteNonQuery();

                    if (affected > 0)
                    {
                        return new AddFriendResponseDto
                        {
                            Success = true,
                            Message = $"Đã hủy kết bạn với '{kw}'."
                        };
                    }
                }

                return new AddFriendResponseDto
                {
                    Success = false,
                    Message = $"Bạn và '{kw}' hiện không phải bạn bè."
                };
            }
        }

        private void SaveProofImageToSql(UploadProofRequestDto req)
        {
            string fileName = SaveBase64ToImageFile(req.ProofImageBase64, $"proof_{req.SplitId}");
            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                string sql = @"UPDATE SplitBills 
                               SET ProofImagePath = @path, StatusNote = @note 
                               WHERE SplitID = @sid";
                using (SqlCommand cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@path", fileName);
                    cmd.Parameters.AddWithValue("@note", $"Đã gửi ảnh bill lúc {DateTime.Now:HH:mm}");
                    cmd.Parameters.AddWithValue("@sid", req.SplitId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private void VerifySplitBillInSql(VerifyBillRequestDto req)
        {
            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                string sql = @"UPDATE SplitBills 
                               SET IsPaid = 1, PaidAt = GETDATE(), StatusNote = @note 
                               WHERE SplitID = @sid";
                using (SqlCommand cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@note", $"{req.VerifierName} đã xác nhận hoàn tất!");
                    cmd.Parameters.AddWithValue("@sid", req.SplitId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private void UpdateUserBudgetInSql(UpdateBudgetRequestDto req)
        {
            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                using (SqlCommand cmd = new SqlCommand("UPDATE Users SET MonthlyBudget = @b WHERE UserID = @uid", conn))
                {
                    cmd.Parameters.AddWithValue("@b", Math.Max(0, req.NewMonthlyBudget));
                    cmd.Parameters.AddWithValue("@uid", req.UserId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private void UpdateCategoryBudgetInSql(UpdateCategoryBudgetRequestDto req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Category) || req.NewLimit < 0) return;

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();
                if (req.NewLimit == 0)
                {
                    using (SqlCommand del = new SqlCommand("DELETE FROM UserCategoryBudgets WHERE UserID = @uid AND Category = @cat", conn))
                    {
                        del.Parameters.AddWithValue("@uid", req.UserId);
                        del.Parameters.AddWithValue("@cat", req.Category);
                        del.ExecuteNonQuery();
                    }
                }
                else
                {
                    string upsertSql = @"
IF EXISTS (SELECT 1 FROM UserCategoryBudgets WHERE UserID = @uid AND Category = @cat)
    UPDATE UserCategoryBudgets SET BudgetLimit = @lim WHERE UserID = @uid AND Category = @cat;
ELSE
    INSERT INTO UserCategoryBudgets (UserID, Category, BudgetLimit) VALUES (@uid, @cat, @lim);";

                    using (SqlCommand cmd = new SqlCommand(upsertSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@uid", req.UserId);
                        cmd.Parameters.AddWithValue("@cat", req.Category);
                        cmd.Parameters.AddWithValue("@lim", req.NewLimit);
                        cmd.ExecuteNonQuery();
                    }
                }

                using (SqlCommand syncTotal = new SqlCommand(
                    "UPDATE Users SET MonthlyBudget = ISNULL((SELECT SUM(BudgetLimit) FROM UserCategoryBudgets WHERE UserID = @uid), 0) WHERE UserID = @uid", conn))
                {
                    syncTotal.Parameters.AddWithValue("@uid", req.UserId);
                    syncTotal.ExecuteNonQuery();
                }
            }
        }

        private int? GetUserIdByName(SqlConnection conn, string nameOrHandle)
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
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("@n", clean);
                cmd.Parameters.AddWithValue("@ns", noSpace);
                object? val = cmd.ExecuteScalar();
                return val != null && val != DBNull.Value ? Convert.ToInt32(val) : (int?)null;
            }
        }

        private string SaveBase64ToImageFile(string base64, string prefix)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            try
            {
                string fileName = $"{prefix}_{Guid.NewGuid():N}.jpg";
                string fullPath = Path.Combine(storageFolder, fileName);
                byte[] bytes = Convert.FromBase64String(base64);
                File.WriteAllBytes(fullPath, bytes);
                return fileName;
            }
            catch
            {
                return "";
            }
        }

        private UpdateProfileResponseDto UpdateUserProfileInSql(UpdateProfileRequestDto req)
        {
            if (req == null || req.UserId <= 0)
            {
                return new UpdateProfileResponseDto { Success = false, Message = "Phiên đăng nhập không hợp lệ!" };
            }

            using (SqlConnection conn = new SqlConnection(dbConnStr))
            {
                conn.Open();

                string currentUsername = "";
                string currentFullName = "";
                string currentAvatarPath = "";
                using (SqlCommand getCmd = new SqlCommand("SELECT Username, FullName, ISNULL(AvatarPath, '') FROM Users WHERE UserID = @uid", conn))
                {
                    getCmd.Parameters.AddWithValue("@uid", req.UserId);
                    using (SqlDataReader r = getCmd.ExecuteReader())
                    {
                        if (!r.Read())
                        {
                            return new UpdateProfileResponseDto { Success = false, Message = "Không tìm thấy tài khoản!" };
                        }
                        currentUsername = r.GetString(0);
                        currentFullName = r.GetString(1).Replace(" (Bạn)", "").Trim();
                        currentAvatarPath = r.IsDBNull(2) ? "" : r.GetString(2);
                    }
                }

                string nextFullName = currentFullName;
                if (req.UpdateFullName)
                {
                    string cleanName = (req.NewFullName ?? "").Replace(" (Bạn)", "").Trim();
                    if (string.IsNullOrWhiteSpace(cleanName))
                    {
                        return new UpdateProfileResponseDto { Success = false, Message = "Tên hiển thị không được để trống!" };
                    }
                    nextFullName = cleanName.Length > 100 ? cleanName.Substring(0, 100) : cleanName;
                }

                string nextUsername = currentUsername;
                if (req.UpdateUsername)
                {
                    string rawId = (req.NewUsername ?? "").Trim().TrimStart('@');
                    string cleanId = rawId.ToLowerInvariant().Replace(" ", "");
                    if (string.IsNullOrWhiteSpace(cleanId) || cleanId.Length < 2)
                    {
                        return new UpdateProfileResponseDto { Success = false, Message = "ID người dùng phải có ít nhất 2 ký tự (không khoảng trắng)!" };
                    }
                    if (cleanId.Length > 50)
                    {
                        return new UpdateProfileResponseDto { Success = false, Message = "ID người dùng tối đa 50 ký tự!" };
                    }

                    using (SqlCommand chk = new SqlCommand("SELECT COUNT(1) FROM Users WHERE LOWER(Username) = @u AND UserID <> @uid", conn))
                    {
                        chk.Parameters.AddWithValue("@u", cleanId);
                        chk.Parameters.AddWithValue("@uid", req.UserId);
                        if (Convert.ToInt32(chk.ExecuteScalar()) > 0)
                        {
                            return new UpdateProfileResponseDto { Success = false, Message = $"ID @{cleanId} đã có người sử dụng! Vui lòng chọn ID khác." };
                        }
                    }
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
                            {
                                return new UpdateProfileResponseDto { Success = false, Message = "Ảnh đại diện quá lớn (tối đa 2MB)!" };
                            }
                        }
                        catch
                        {
                            return new UpdateProfileResponseDto { Success = false, Message = "Ảnh đại diện không hợp lệ!" };
                        }

                        string savedFile = SaveBase64ToImageFile(req.NewAvatarBase64, $"avatar_{req.UserId}");
                        if (string.IsNullOrEmpty(savedFile))
                        {
                            return new UpdateProfileResponseDto { Success = false, Message = "Không thể lưu ảnh đại diện!" };
                        }
                        nextAvatarPath = savedFile;
                    }
                }

                using (SqlCommand upd = new SqlCommand("UPDATE Users SET Username = @u, FullName = @fn, AvatarPath = @av WHERE UserID = @uid", conn))
                {
                    upd.Parameters.AddWithValue("@u", nextUsername);
                    upd.Parameters.AddWithValue("@fn", nextFullName);
                    upd.Parameters.AddWithValue("@av", string.IsNullOrEmpty(nextAvatarPath) ? (object)DBNull.Value : nextAvatarPath);
                    upd.Parameters.AddWithValue("@uid", req.UserId);
                    upd.ExecuteNonQuery();
                }

                if (req.UpdateAvatar && !string.IsNullOrEmpty(currentAvatarPath) &&
                    !string.Equals(currentAvatarPath, nextAvatarPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteStorageFile(currentAvatarPath);
                }

                return new UpdateProfileResponseDto
                {
                    Success = true,
                    Message = "Đã cập nhật hồ sơ thành công!",
                    UserId = req.UserId,
                    Username = nextUsername,
                    FullName = nextFullName,
                    AvatarBase64 = string.IsNullOrEmpty(nextAvatarPath) ? "" : ReadImageFileAsBase64(nextAvatarPath)
                };
            }
        }

        private bool DeletePostInSql(DeletePostRequestDto? req)
        {
            if (req == null || req.PostId <= 0 || req.UserId <= 0) return false;
            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            string imgPath = "";
            using (var chk = new SqlCommand("SELECT ISNULL(ImagePath, '') FROM ExpensePosts WHERE PostID = @pid AND UserID = @uid", conn))
            {
                chk.Parameters.AddWithValue("@pid", req.PostId);
                chk.Parameters.AddWithValue("@uid", req.UserId);
                object? val = chk.ExecuteScalar();
                if (val == null || val == DBNull.Value) return false;
                imgPath = val.ToString() ?? "";
            }

            var proofPaths = new List<string>();
            using (var pCmd = new SqlCommand("SELECT ISNULL(ProofImagePath, '') FROM SplitBills WHERE PostID = @pid AND ISNULL(ProofImagePath, '') <> ''", conn))
            {
                pCmd.Parameters.AddWithValue("@pid", req.PostId);
                using var r = pCmd.ExecuteReader();
                while (r.Read()) proofPaths.Add(r.GetString(0));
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

            if (!string.IsNullOrEmpty(imgPath)) TryDeleteStorageFile(imgPath);
            foreach (string proof in proofPaths) TryDeleteStorageFile(proof);
            return true;
        }

        private void ResetUserExpensesInSql(ResetExpenseRequestDto? req)
        {
            if (req == null || req.UserId <= 0) return;
            using SqlConnection conn = new SqlConnection(dbConnStr);
            conn.Open();
            using var cmd = new SqlCommand("UPDATE Users SET ExpenseResetAt = GETDATE() WHERE UserID = @uid", conn);
            cmd.Parameters.AddWithValue("@uid", req.UserId);
            cmd.ExecuteNonQuery();
        }

        private void TryDeleteStorageFile(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            try
            {
                string safeName = Path.GetFileName(fileName);
                if (string.IsNullOrEmpty(safeName)) return;
                string fullPath = Path.Combine(storageFolder, safeName);
                if (File.Exists(fullPath)) File.Delete(fullPath);
            }
            catch { }
        }

        private string ReadImageFileAsBase64(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            try
            {
                string safeName = Path.GetFileName(fileName);
                string fullPath = Path.Combine(storageFolder, safeName);
                if (!File.Exists(fullPath)) return "";
                return Convert.ToBase64String(File.ReadAllBytes(fullPath));
            }
            catch
            {
                return "";
            }
        }
    }
}