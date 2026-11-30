namespace PocketLog.Shared
{
    // Các loại lệnh giao tiếp giữa Client và Server
    public static class PacketType
    {
        public const string LOGIN_REQ = "LOGIN_REQ";
        public const string LOGIN_RES = "LOGIN_RES";
        public const string SYNC_REQ = "SYNC_REQ";
        public const string SYNC_RES = "SYNC_RES";
        public const string CREATE_POST_REQ = "CREATE_POST_REQ";
        public const string ADD_FRIEND_REQ = "ADD_FRIEND_REQ";
        public const string ADD_FRIEND_RES = "ADD_FRIEND_RES";
        public const string REMOVE_FRIEND_REQ = "REMOVE_FRIEND_REQ";
        public const string UPLOAD_PROOF_REQ = "UPLOAD_PROOF_REQ";
        public const string VERIFY_BILL_REQ = "VERIFY_BILL_REQ";
        public const string UPDATE_BUDGET_REQ = "UPDATE_BUDGET_REQ";
        public const string UPDATE_CATEGORY_BUDGET_REQ = "UPDATE_CATEGORY_BUDGET_REQ";
        public const string REFRESH_BROADCAST = "REFRESH_BROADCAST";
        public const string RESPOND_FRIEND_REQ = "RESPOND_FRIEND_REQ";
        public const string TOGGLE_LIKE_REQ = "TOGGLE_LIKE_REQ";
        public const string SEND_CHAT_REQ = "SEND_CHAT_REQ";
        public const string CHAT_MESSAGE_PUSH = "CHAT_MESSAGE_PUSH";
        public const string MARK_CHAT_READ_REQ = "MARK_CHAT_READ_REQ";
        public const string UPDATE_PROFILE_REQ = "UPDATE_PROFILE_REQ";
        public const string UPDATE_PROFILE_RES = "UPDATE_PROFILE_RES";
        public const string DELETE_POST_REQ = "DELETE_POST_REQ";
        public const string RESET_EXPENSE_REQ = "RESET_EXPENSE_REQ";
    }
}