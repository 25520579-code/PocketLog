using System.Collections.Generic;

namespace PocketLog.Shared
{
    // 1. Gói tin Đăng nhập & Đăng ký
    public class LoginRequestDto
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string FullName { get; set; } = "";
        public bool IsRegister { get; set; }
        public int InitialBudget { get; set; } = 0;
    }

    public class LoginResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public int MonthlyBudget { get; set; }
        public string AvatarBase64 { get; set; } = "";
    }

    // 2. Gói tin Bạn bè
    public class FriendDto
    {
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public bool IsOnline { get; set; }
        public string FriendStatus { get; set; } = "None";
        public string AvatarBase64 { get; set; } = "";
    }

    public class AddFriendRequestDto
    {
        public int RequesterId { get; set; }
        public string TargetKeyword { get; set; } = "";
    }

    public class AddFriendResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
    }

    // 3. Gói tin Bài đăng Locket & Chi tiêu
    public class PostDto
    {
        public int PostId { get; set; }
        public int AuthorId { get; set; }
        public string AuthorName { get; set; } = "";
        public bool HasTag { get; set; }
        public List<string> TaggedFriends { get; set; } = new List<string>();
        public string Category { get; set; } = "";
        public string NoteTop { get; set; } = "";
        public string CaptionInside { get; set; } = "";
        public int Amount { get; set; }
        public string Time { get; set; } = "";
        public string ImageBase64 { get; set; } = "";
        public bool IsAuthorOnline { get; set; }
        public int LikeCount { get; set; }
        public bool IsLikedByMe { get; set; }
        public List<string> LikedByNames { get; set; } = new List<string>();
        public string AuthorAvatarBase64 { get; set; } = "";
        public bool CountsInCurrentCycle { get; set; } = true;
    }

    // 4. Gói tin Chia tiền hóa đơn (SplitBills)
    public class SplitBillDto
    {
        public int SplitId { get; set; }
        public int PostId { get; set; }
        public int CreditorId { get; set; }
        public string CreditorName { get; set; } = "";
        public int DebtorId { get; set; }
        public string DebtorName { get; set; } = "";
        public string Title { get; set; } = "";
        public string Category { get; set; } = "";
        public int TotalAmount { get; set; }
        public int AmountOwed { get; set; }
        public string SplitDetail { get; set; } = "";
        public string Time { get; set; } = "";
        public bool IsSentProof { get; set; }
        public bool IsPaid { get; set; }
        public string ProofImageBase64 { get; set; } = "";
        public string StatusNote { get; set; } = "";
        public bool CountsInCurrentCycle { get; set; } = true;
    }

    public class UploadProofRequestDto
    {
        public int SplitId { get; set; }
        public int UserId { get; set; }
        public string ProofImageBase64 { get; set; } = "";
    }

    public class VerifyBillRequestDto
    {
        public int SplitId { get; set; }
        public string VerifierName { get; set; } = "";
    }

    public class UpdateBudgetRequestDto
    {
        public int UserId { get; set; }
        public int NewMonthlyBudget { get; set; }
    }

    public class UpdateCategoryBudgetRequestDto
    {
        public int UserId { get; set; }
        public string Category { get; set; } = "";
        public int NewLimit { get; set; }
    }

    // 5. Gói tin Đồng bộ toàn bộ dữ liệu về Client
    public class FriendRequestDto
    {
        public int RequesterId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public bool IsOnline { get; set; }
        public string CreatedAt { get; set; } = "";
        public string AvatarBase64 { get; set; } = "";
    }

    public class RespondFriendRequestDto
    {
        public int RequesterId { get; set; }
        public int AddresseeId { get; set; }
        public bool Accept { get; set; }
    }

    public class ToggleLikeRequestDto
    {
        public int PostId { get; set; }
        public int UserId { get; set; }
    }

    public class ChatMessageDto
    {
        public int MessageId { get; set; }
        public int SenderId { get; set; }
        public string SenderName { get; set; } = "";
        public int ReceiverId { get; set; }
        public string Content { get; set; } = "";
        public bool IsRead { get; set; }
        public string CreatedAt { get; set; } = "";
    }

    public class SendChatRequestDto
    {
        public int SenderId { get; set; }
        public int ReceiverId { get; set; }
        public string Content { get; set; } = "";
    }

    public class MarkChatReadRequestDto
    {
        public int UserId { get; set; }
        public int PeerId { get; set; }
    }

    public class UpdateProfileRequestDto
    {
        public int UserId { get; set; }
        public string? NewFullName { get; set; }
        public string? NewUsername { get; set; }
        public string? NewAvatarBase64 { get; set; }
        public bool UpdateFullName { get; set; }
        public bool UpdateUsername { get; set; }
        public bool UpdateAvatar { get; set; }
    }

    public class UpdateProfileResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public string AvatarBase64 { get; set; } = "";
    }

    public class DeletePostRequestDto
    {
        public int PostId { get; set; }
        public int UserId { get; set; }
    }

    public class ResetExpenseRequestDto
    {
        public int UserId { get; set; }
    }

    public class SyncDataResponseDto
    {
        public string MyFullName { get; set; } = "";
        public string MyUsername { get; set; } = "";
        public string MyAvatarBase64 { get; set; } = "";
        public string CurrentMonthLabel { get; set; } = "";
        public string ExpenseResetAt { get; set; } = "";
        public int MonthlyBudget { get; set; }
        public Dictionary<string, int> CategoryBudgets { get; set; } = new Dictionary<string, int>();
        public List<FriendDto> MyFriends { get; set; } = new List<FriendDto>();
        public List<FriendDto> SuggestedUsers { get; set; } = new List<FriendDto>();
        public List<FriendRequestDto> IncomingFriendRequests { get; set; } = new List<FriendRequestDto>();
        public List<PostDto> Posts { get; set; } = new List<PostDto>();
        public List<SplitBillDto> SplitBills { get; set; } = new List<SplitBillDto>();
        public List<ChatMessageDto> Messages { get; set; } = new List<ChatMessageDto>();
    }
}