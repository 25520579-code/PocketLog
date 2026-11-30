using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using PocketLog.Shared;

namespace PocketLog.Server
{
    public partial class Server
    {
        private async Task ProcessPacketAsync(TcpClient client, Stream stream, TcpPacket packet)
        {
            // Bắt lỗi từng gói tin: lỗi SQL/dữ liệu sai không được làm rớt kết nối của client
            try
            {
                // Chỉ cho phép LOGIN_REQ khi chưa đăng nhập
                if (packet.Type != PacketType.LOGIN_REQ &&
                    (!connectedClients.TryGetValue(client, out int authUid) || authUid <= 0))
                {
                    Log($"⚠ Bỏ qua gói {packet.Type} từ client chưa đăng nhập.");
                    return;
                }

                await DispatchPacketAsync(client, stream, packet);
            }
            catch (Exception ex)
            {
                Log($"❌ Lỗi xử lý gói {packet.Type}: {ex.Message}");
            }
        }

        private async Task DispatchPacketAsync(TcpClient client, Stream stream, TcpPacket packet)
        {
            switch (packet.Type)
            {
                case PacketType.LOGIN_REQ:
                    {
                        var req = packet.GetPayload<LoginRequestDto>();
                        var res = HandleLoginSql(req);
                        // Gán userId TRƯỚC khi trả LOGIN_RES để SYNC_REQ ngay sau đó không bị từ chối
                        if (res.Success) connectedClients[client] = res.UserId;
                        await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.LOGIN_RES, res));

                        if (res.Success)
                        {
                            RefreshOnlineListUI();
                            string actionTxt = req.IsRegister ? "đăng ký mới & đăng nhập" : "đăng nhập";
                            Log($"🔑 [{res.FullName}] (ID={res.UserId}) đã {actionTxt}.");
                            await BroadcastRefreshToAllClientsAsync();
                        }
                        else
                        {
                            Log($"⚠ Từ chối xác thực '{req?.Username}': {res.Message}");
                        }
                        break;
                    }

                case PacketType.SYNC_REQ:
                    {
                        // Chỉ trả dữ liệu của chính user đã đăng nhập trên kết nối này
                        int userId = connectedClients[client];
                        var syncData = BuildSyncDataForUser(userId);
                        await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                        break;
                    }

                case PacketType.CREATE_POST_REQ:
                    {
                        var postDto = packet.GetPayload<PostDto>();
                        if (postDto == null) break;
                        postDto.AuthorId = connectedClients[client];
                        SaveNewPostToSql(postDto);
                        Log($"📸 [{postDto.AuthorName}] vừa đăng ảnh mới: {postDto.NoteTop}");
                        await BroadcastRefreshToAllClientsAsync();
                        break;
                    }

                case PacketType.ADD_FRIEND_REQ:
                    {
                        var req = packet.GetPayload<AddFriendRequestDto>();
                        if (req == null) break;
                        req.RequesterId = connectedClients[client];
                        var res = AddFriendInSql(req);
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
                        var res = RemoveFriendInSql(req);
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
                        SaveProofImageToSql(req);
                        Log($"🧾 Đã nhận ảnh bill chuyển khoản cho khoản chia #{req.SplitId}");
                        await BroadcastRefreshToAllClientsAsync();
                        break;
                    }

                case PacketType.VERIFY_BILL_REQ:
                    {
                        var req = packet.GetPayload<VerifyBillRequestDto>();
                        if (req == null) break;
                        VerifySplitBillInSql(req);
                        Log($"✓ [{req.VerifierName}] đã xác nhận hoàn tất khoản chia #{req.SplitId}");
                        await BroadcastRefreshToAllClientsAsync();
                        break;
                    }

                case PacketType.UPDATE_BUDGET_REQ:
                    {
                        var req = packet.GetPayload<UpdateBudgetRequestDto>();
                        if (req == null) break;
                        req.UserId = connectedClients[client];
                        UpdateUserBudgetInSql(req);
                        Log($"💰 User#{req.UserId} cập nhật tổng hạn mức: {req.NewMonthlyBudget:N0}đ");
                        var syncData = BuildSyncDataForUser(req.UserId);
                        await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                        break;
                    }

                case PacketType.UPDATE_CATEGORY_BUDGET_REQ:
                    {
                        var req = packet.GetPayload<UpdateCategoryBudgetRequestDto>();
                        if (req == null) break;
                        req.UserId = connectedClients[client];
                        UpdateCategoryBudgetInSql(req);
                        Log($"📊 User#{req.UserId} đặt hạn mức '{req.Category}': {req.NewLimit:N0}đ");
                        var syncData = BuildSyncDataForUser(req.UserId);
                        await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                        break;
                    }

                case PacketType.RESPOND_FRIEND_REQ:
                    {
                        var req = packet.GetPayload<RespondFriendRequestDto>();
                        if (req == null) break;
                        req.AddresseeId = connectedClients[client];
                        var res = RespondFriendRequestInSql(req);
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
                        bool liked = TogglePostLikeInSql(req);
                        Log($"❤️ User#{req.UserId} {(liked ? "thích" : "bỏ thích")} bài #{req.PostId}");
                        await BroadcastRefreshToAllClientsAsync();
                        break;
                    }

                case PacketType.SEND_CHAT_REQ:
                    {
                        var req = packet.GetPayload<SendChatRequestDto>();
                        if (req == null) break;
                        req.SenderId = connectedClients[client];
                        var msg = SaveChatMessageToSql(req);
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
                        MarkChatReadInSql(req);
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
                            res = UpdateUserProfileInSql(req);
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
                            RefreshOnlineListUI();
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
                        if (DeletePostInSql(req))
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
                        ResetUserExpensesInSql(req);
                        Log($"🔄 User#{req.UserId} đã reset chu kỳ chi tiêu tháng");
                        var syncData = BuildSyncDataForUser(req.UserId);
                        await SendToClientSafeAsync(client, TcpPacket.Create(PacketType.SYNC_RES, syncData));
                        break;
                    }

                default:
                    Log($"⚠ Gói tin không được hỗ trợ: {packet.Type}");
                    break;
            }
        }
    }
}