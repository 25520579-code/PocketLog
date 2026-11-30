using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Guna.UI2.WinForms;
using PocketLog.Shared;

namespace PocketLog.Client
{
    public partial class Client : Form
    {
        public class SmoothScrollPanel : Panel
        {
            public SmoothScrollPanel()
            {
                this.DoubleBuffered = true;
                this.SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            }
        }

        protected class BufferedTableLayout : TableLayoutPanel
        {
            public BufferedTableLayout()
            {
                this.DoubleBuffered = true;
                this.BackColor = Color.Transparent;
            }
        }

        private sealed class BufferedGunaPanel : Guna2Panel
        {
            public BufferedGunaPanel()
            {
                this.DoubleBuffered = true;
                this.SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            }
        }

        protected enum UiIcon
        {
            Brand, Feed, Camera, Wallet, Photo, Users, UserPlus,
            Send, Clipboard, SwitchCam, Close, Check, Upload,
            Tag, Receipt, Food, Fuel, Shirt, Home, Cart, Book,
            ChevronDown, ChevronUp, ChevronLeft,
            Moon, Sun, Eye, EyeOff,
            Heart, HeartFilled, ArrowRight, Chat,
            Edit, IdBadge, Trash, Reset
        }

        private Guna2BorderlessForm borderlessForm;
        private Guna2Panel pnlHeader, pnlMainContainer, pnlBottomNav;
        private Panel pnlHeaderDivider;
        private Guna2GradientPanel pnlLogoBadge;
        private PictureBox picLogoIcon;
        private Guna2Panel pnlHeaderUserChip;
        private Guna2CircleButton avtHeaderUser;
        private GradientPillButton btnTabFeed, btnTabCamera, btnTabExpense;
        private Guna2Button btnLogoutTop, btnThemeToggle;
        private Label lblHeaderUser;
        private readonly ToolTip uiToolTip = new ToolTip();

        private Panel pnlDrawerBackdrop;
        private Guna2Panel pnlFriendsDrawer;
        private System.Windows.Forms.Timer drawerTimer;
        private int drawerTargetX;

        // Quản lý Socket TCP & Callback phản hồi UI
        private TcpClient tcpClient;
        private NetworkStream netStream;
        private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        private bool isConnected = false;
        private Action<string> onAuthFailedUI;
        private string friendDrawerFeedback = "";
        private bool friendDrawerFeedbackSuccess = true;

        private string currentServerIp = "127.0.0.1";
        private int currentServerPort = 8888;
        private int currentUserId = 0;
        private string currentUsername = "";
        private string currentFullName = "";
        private string currentAvatarBase64 = "";
        private Image currentAvatarImage;
        private string headerUserFullName = "";
        private bool isHeaderUserHovered = false;
        private MouseWheelScrollFilter wheelScrollFilter;
        private bool wheelFilterRegistered;

        // Bảng màu động theo Light / Dark theme (đồng bộ qua ApplyThemeColors)
        private Color clrAppBg = Color.FromArgb(244, 246, 251);
        private Color clrCardBg = Color.FromArgb(255, 255, 255);
        private Color clrInputBg = Color.FromArgb(238, 242, 249);
        private Color clrPrimaryGreen = Color.FromArgb(79, 70, 229);
        private Color clrAccentSecondary = Color.FromArgb(14, 165, 233);
        private Color clrSoftGreenBg = Color.FromArgb(238, 242, 255);
        private Color clrSoftGreenBorder = Color.FromArgb(199, 210, 254);
        private Color clrIndigo = Color.FromArgb(51, 65, 85);
        private Color clrSoftIndigo = Color.FromArgb(226, 232, 244);
        private Color clrRedDanger = Color.FromArgb(244, 63, 94);
        private Color clrSoftRedBg = Color.FromArgb(255, 228, 235);
        private Color clrBorderLight = Color.FromArgb(226, 232, 244);
        private Color clrTextMain = Color.FromArgb(15, 23, 42);
        private Color clrTextMuted = Color.FromArgb(100, 116, 139);

        private static readonly string SemiBoldFamilyName = ResolveSemiBoldFamily();

        // Giữ nguyên Key để tương thích 100% với SQL Server
        private readonly (string Key, string ShortLabel, string Emoji)[] standardCategories = new[]
        {
            ("🍜 Đồ ăn/Thức uống", "Ăn uống", "🍜"),
            ("⛽ Xăng cộ", "Xăng cộ", "⛽"),
            ("👕 Quần áo", "Quần áo", "👕"),
            ("🏠 Tiền trọ", "Tiền trọ", "🏠"),
            ("🛒 Mua sắm", "Mua sắm", "🛒"),
            ("📚 Học tập/Khác", "Học tập", "📚")
        };

        public class FriendUser
        {
            public int UserId { get; set; }
            public string Name { get; set; } = "";
            public string Handle { get; set; } = "";
            public bool IsOnline { get; set; }
            public string FriendStatus { get; set; } = "Friend"; // "Friend" | "OutgoingPending" | "IncomingPending" | "None"
            public string AvatarBase64 { get; set; } = "";
            public Image AvatarImage { get; set; }
        }

        public class LocketPost
        {
            public int PostId { get; set; }
            public bool IsMine { get; set; }
            public string Author { get; set; } = "";
            public bool HasTag { get; set; }
            public List<string> TaggedFriends { get; set; } = new List<string>();
            public string Category { get; set; } = "";
            public string NoteTop { get; set; } = "";
            public string CaptionInside { get; set; } = "";
            public int Amount { get; set; }
            public string Time { get; set; } = "";
            public string Emoji { get; set; } = "📷";
            public Color PhotoBg { get; set; }
            public Image CustomImage { get; set; }
            public Image AuthorAvatarImage { get; set; }
            public bool CountsInCurrentCycle { get; set; } = true;
        }

        public class TaggedDebtItem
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
            public int MyShare { get; set; }
            public string SplitDetail { get; set; } = "";
            public string Time { get; set; } = "";
            public bool IsSentProof { get; set; }
            public bool IsConfirmedPaid { get; set; }
            public Image ProofImage { get; set; }
            public string StatusNote { get; set; } = "";
            public bool CountsInCurrentCycle { get; set; } = true;
        }

        private readonly List<FriendUser> myFriends = new List<FriendUser>();
        private readonly List<FriendUser> friendSuggestions = new List<FriendUser>();
        private readonly List<FriendRequestDto> incomingFriendRequests = new List<FriendRequestDto>();
        private readonly List<LocketPost> posts = new List<LocketPost>();
        private readonly List<TaggedDebtItem> taggedDebts = new List<TaggedDebtItem>();
        private readonly Dictionary<string, int> categoryBudgets = new Dictionary<string, int>();
        private readonly Dictionary<string, Image> postImageCache = new Dictionary<string, Image>();
        private readonly Dictionary<string, Image> proofImageCache = new Dictionary<string, Image>();
        private readonly Dictionary<string, Image> avatarImageCache = new Dictionary<string, Image>();

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int TenthsPt, int Style, bool SemiBold), Font> PaintFontCache
            = new System.Collections.Concurrent.ConcurrentDictionary<(int, int, bool), Font>();

        // Chat state
        private readonly List<ChatMessageDto> chatMessages = new List<ChatMessageDto>();
        private int chatPeerId = 0;
        private string chatPeerName = "";

        private int totalBudgetLimit = 0;
        private string currentMonthLabel = $"Tháng {DateTime.Now.Month}/{DateTime.Now.Year}";
        private string currentExpenseResetAt = "";
        private bool isUnpaidDropdownOpen = false;
        private int selectedSplitId = 0;
        private string activeTabName = "AUTH";
        private readonly List<string> activeTabs = new List<string>();
        private readonly Dictionary<string, Panel> paneHosts = new Dictionary<string, Panel>();
        private bool isFeedShowingGallery = false;
        private Label lblSplitModeHint;

        protected const int SplitCapableMinWidth = 1100;
        protected bool IsSplitModeCapable => this.WindowState == FormWindowState.Maximized || this.ClientSize.Width >= SplitCapableMinWidth;
        protected bool IsTabActive(string tabKey) => activeTabs.Contains(tabKey);

        protected const int DefaultColWidth = 560;
        protected const int MaxColWidth = 760;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED: tránh nháy nền trắng khi đổi tab / vẽ lại control con
                return cp;
            }
        }

        public Client()
        {
            InitializeComponent();
            this.DoubleBuffered = true;
            LoadThemePreference();
            ApplyThemeColors();
            InitializeDefaultBudgets();
            SetupPhoneShell();
            ShowAuthScreen();
            RegisterMouseWheelFilter();
            this.FormClosing += (s, e) =>
            {
                StopWebcam();
                CloseCurrentSocket();
                DisposeCachedImages();
            };
            this.FormClosed += (s, e) => UnregisterMouseWheelFilter();
            this.Disposed += (s, e) => UnregisterMouseWheelFilter();
        }

        private static string ResolveSemiBoldFamily()
        {
            try
            {
                using var test = new FontFamily("Segoe UI Semibold");
                return test.Name;
            }
            catch
            {
                return "Segoe UI";
            }
        }

        protected Font FontRegular(float size) => new Font("Segoe UI", size, FontStyle.Regular);
        protected Font FontMedium(float size) => SemiBoldFamilyName == "Segoe UI Semibold"
            ? new Font("Segoe UI Semibold", size, FontStyle.Regular)
            : new Font("Segoe UI", size, FontStyle.Bold);
        protected Font FontBold(float size) => new Font("Segoe UI", size, FontStyle.Bold);

        /// <summary>Font dùng riêng trong OnPaint/Measure (cache tĩnh, KHÔNG dispose).</summary>
        protected static Font GetCachedPaintFont(float size, FontStyle style = FontStyle.Regular, bool useSemiBold = false)
        {
            int tenths = Math.Max(40, (int)Math.Round(size * 10f));
            bool semi = useSemiBold && SemiBoldFamilyName == "Segoe UI Semibold";
            FontStyle resolvedStyle = (useSemiBold && !semi) ? FontStyle.Bold : style;
            return PaintFontCache.GetOrAdd((tenths, (int)resolvedStyle, semi), key =>
            {
                string family = key.SemiBold ? "Segoe UI Semibold" : "Segoe UI";
                return new Font(family, key.TenthsPt / 10f, (FontStyle)key.Style);
            });
        }

        protected string GetCategoryCleanName(string key)
        {
            if (string.IsNullOrEmpty(key)) return "Khoảnh khắc Pocket";
            if (key.Contains("Đồ ăn")) return "Đồ ăn & Thức uống";
            if (key.Contains("Xăng")) return "Xăng cộ";
            if (key.Contains("Quần áo")) return "Quần áo";
            if (key.Contains("Tiền trọ")) return "Tiền trọ";
            if (key.Contains("Mua sắm")) return "Mua sắm";
            if (key.Contains("Học tập")) return "Học tập & Khác";
            return key.Trim();
        }

        protected string GetCategoryShortClean(string key)
        {
            if (string.IsNullOrEmpty(key)) return "Cá nhân";
            foreach (var c in standardCategories)
            {
                if (c.Key == key || c.ShortLabel == key) return c.ShortLabel;
            }
            return GetCategoryCleanName(key);
        }

        protected UiIcon GetCategoryIcon(string key)
        {
            if (string.IsNullOrEmpty(key)) return UiIcon.Camera;
            if (key.Contains("Đồ ăn") || key.Contains("Ăn uống")) return UiIcon.Food;
            if (key.Contains("Xăng")) return UiIcon.Fuel;
            if (key.Contains("Quần áo")) return UiIcon.Shirt;
            if (key.Contains("Tiền trọ")) return UiIcon.Home;
            if (key.Contains("Mua sắm")) return UiIcon.Cart;
            if (key.Contains("Học tập")) return UiIcon.Book;
            return UiIcon.Tag;
        }

        protected Color GetCategoryAccentColor(string categoryKey)
        {
            if (string.IsNullOrWhiteSpace(categoryKey)) return CurrentTheme?.AccentPrimary ?? clrPrimaryGreen;
            string k = categoryKey.Trim();
            if (k.Contains("Đồ ăn", StringComparison.OrdinalIgnoreCase) || k.Contains("Ăn uống", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(249, 115, 22);   // #F97316
            if (k.Contains("Xăng", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(14, 165, 233);   // #0EA5E9
            if (k.Contains("Quần áo", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(139, 92, 246);   // #8B5CF6
            if (k.Contains("Tiền trọ", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(16, 185, 129);   // #10B981
            if (k.Contains("Mua sắm", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(236, 72, 153);   // #EC4899
            if (k.Contains("Học tập", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(245, 158, 11);   // #F59E0B
            return CurrentTheme?.AccentPrimary ?? clrPrimaryGreen;
        }

        protected static string GetShortVietnameseName(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName)) return "";
            string[] parts = fullName.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "";
            if (parts.Length == 1) return parts[0];
            if (parts.Length == 2) return parts[0] + " " + parts[1];
            return parts[parts.Length - 2] + " " + parts[parts.Length - 1];
        }

        private void InitializeDefaultBudgets()
        {
            categoryBudgets.Clear();
            categoryBudgets["🍜 Đồ ăn/Thức uống"] = 0;
            categoryBudgets["⛽ Xăng cộ"] = 0;
            categoryBudgets["👕 Quần áo"] = 0;
            categoryBudgets["🏠 Tiền trọ"] = 0;
            categoryBudgets["🛒 Mua sắm"] = 0;
            categoryBudgets["📚 Học tập/Khác"] = 0;
        }

        private void DisposeCachedImages()
        {
            var disposedSet = new HashSet<Image>();

            foreach (var img in postImageCache.Values)
            {
                if (img != null && disposedSet.Add(img))
                {
                    try { img.Dispose(); } catch { }
                }
            }
            postImageCache.Clear();

            foreach (var img in proofImageCache.Values)
            {
                if (img != null && disposedSet.Add(img))
                {
                    try { img.Dispose(); } catch { }
                }
            }
            proofImageCache.Clear();

            foreach (var img in avatarImageCache.Values)
            {
                if (img != null && disposedSet.Add(img))
                {
                    try { img.Dispose(); } catch { }
                }
            }
            avatarImageCache.Clear();
            currentAvatarImage = null;

            foreach (var p in posts)
            {
                if (p.CustomImage != null && disposedSet.Add(p.CustomImage))
                {
                    try { p.CustomImage.Dispose(); } catch { }
                }
                p.CustomImage = null;
                p.AuthorAvatarImage = null;
            }
            posts.Clear();

            foreach (var d in taggedDebts)
            {
                if (d.ProofImage != null && disposedSet.Add(d.ProofImage))
                {
                    try { d.ProofImage.Dispose(); } catch { }
                }
                d.ProofImage = null;
            }
            taggedDebts.Clear();

            lock (imageKeySnapshotLock)
            {
                knownPostImageKeys.Clear();
                knownProofImageKeys.Clear();
                knownAvatarImageKeys.Clear();
            }
        }

        protected void UpdateHeaderUserUI(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName))
            {
                headerUserFullName = "";
                lblHeaderUser.Text = "";
                avtHeaderUser.Text = "";
                pnlHeaderUserChip.Visible = false;
                btnLogoutTop.Visible = false;
            }
            else
            {
                string clean = fullName.Trim();
                headerUserFullName = clean;
                avtHeaderUser.Text = GetAvatarInitial(clean);
                lblHeaderUser.Text = clean;
                pnlHeaderUserChip.Visible = true;
                btnLogoutTop.Visible = true;
                avtHeaderUser.Invalidate();
                pnlHeaderUserChip.Invalidate();
            }
            LayoutHeaderControls();
        }

        protected static void PaintCircularAvatar(
            Graphics g,
            RectangleF bounds,
            Image avatarImg,
            string initial,
            Color fillColor,
            Font font)
        {
            if (g == null || bounds.Width < 2f || bounds.Height < 2f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (avatarImg != null)
            {
                GraphicsState saved = g.Save();
                try
                {
                    using var clipPath = new GraphicsPath();
                    clipPath.AddEllipse(bounds);
                    g.SetClip(clipPath, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    int side = Math.Min(avatarImg.Width, avatarImg.Height);
                    if (side > 0)
                    {
                        float sx = (avatarImg.Width - side) / 2f;
                        float sy = (avatarImg.Height - side) / 2f;
                        g.DrawImage(avatarImg, bounds, new RectangleF(sx, sy, side, side), GraphicsUnit.Pixel);
                        return;
                    }
                }
                catch { }
                finally
                {
                    g.Restore(saved);
                }
            }

            using (var brush = new SolidBrush(fillColor))
            {
                g.FillEllipse(brush, bounds);
            }

            if (!string.IsNullOrEmpty(initial) && font != null)
            {
                TextRenderer.DrawText(
                    g,
                    initial,
                    font,
                    Rectangle.Round(bounds),
                    Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        protected static string GetAvatarInitial(string name)
        {
            string clean = (name ?? "").Trim();
            if (string.IsNullOrEmpty(clean)) return "U";
            string first = System.Globalization.StringInfo.GetNextTextElement(clean);
            return string.IsNullOrEmpty(first) ? "U" : first.ToUpperInvariant();
        }

        private sealed class MouseWheelScrollFilter : IMessageFilter
        {
            private readonly Client owner;

            public MouseWheelScrollFilter(Client owner)
            {
                this.owner = owner;
            }

            public bool PreFilterMessage(ref Message m)
            {
                const int WM_MOUSEWHEEL = 0x020A;
                if (m.Msg != WM_MOUSEWHEEL || owner == null || owner.IsDisposed || !owner.Visible)
                    return false;

                Control ctrl = Control.FromChildHandle(m.HWnd);
                if (ctrl == null || !ReferenceEquals(ctrl.FindForm(), owner))
                    return false;

                long wp = m.WParam.ToInt64();
                int wheelDelta = (short)((wp >> 16) & 0xFFFF);
                if (wheelDelta == 0) return false;

                long lp = m.LParam.ToInt64();
                Point screenPt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                return owner.RouteMouseWheelAtPoint(screenPt, wheelDelta);
            }
        }

        private void RegisterMouseWheelFilter()
        {
            if (wheelFilterRegistered) return;
            wheelScrollFilter = new MouseWheelScrollFilter(this);
            Application.AddMessageFilter(wheelScrollFilter);
            wheelFilterRegistered = true;
        }

        private void UnregisterMouseWheelFilter()
        {
            if (!wheelFilterRegistered || wheelScrollFilter == null) return;
            try { Application.RemoveMessageFilter(wheelScrollFilter); } catch { }
            wheelScrollFilter = null;
            wheelFilterRegistered = false;
        }

        private static Control FindDeepestVisibleControlAtScreenPoint(Control root, Point screenPt)
        {
            if (root == null || root.IsDisposed || !root.Visible) return null;
            Rectangle rootRect = root.RectangleToScreen(root.ClientRectangle);
            if (!rootRect.Contains(screenPt)) return null;

            for (int i = 0; i < root.Controls.Count; i++)
            {
                Control child = root.Controls[i];
                if (child == null || child.IsDisposed || !child.Visible) continue;
                Control deeper = FindDeepestVisibleControlAtScreenPoint(child, screenPt);
                if (deeper != null) return deeper;
            }
            return root;
        }

        internal bool RouteMouseWheelAtPoint(Point screenPt, int wheelDelta)
        {
            if (IsDisposed || !Visible || wheelDelta == 0) return false;
            if (!RectangleToScreen(ClientRectangle).Contains(screenPt)) return false;

            int deltaY = (int)Math.Round(-(wheelDelta / 120.0) * 76.0);
            if (deltaY == 0) deltaY = -Math.Sign(wheelDelta) * 24;

            if (pnlDrawerBackdrop != null && !pnlDrawerBackdrop.IsDisposed && pnlDrawerBackdrop.Visible)
            {
                Control drawerHit = FindDeepestVisibleControlAtScreenPoint(pnlFriendsDrawer, screenPt);
                for (Control cur = drawerHit; cur != null; cur = cur.Parent)
                {
                    if (cur is AndroidOverlayScrollPanel drawerScroll)
                    {
                        if (drawerScroll.IsScrollable)
                        {
                            drawerScroll.ScrollByDelta(deltaY, animate: true);
                        }
                        return true;
                    }
                    if (cur is ScrollableControl nativeDrawerScroll && nativeDrawerScroll.AutoScroll)
                    {
                        return false;
                    }
                    if (ReferenceEquals(cur, pnlFriendsDrawer)) break;
                }
                return true;
            }

            Control hit = FindDeepestVisibleControlAtScreenPoint(this, screenPt);
            if (hit == null) return false;

            AndroidOverlayScrollPanel targetScroll = null;
            for (Control cur = hit; cur != null; cur = cur.Parent)
            {
                if (cur is ScrollableControl nativeScroll && nativeScroll.AutoScroll && nativeScroll.VerticalScroll.Visible)
                {
                    return false;
                }
                if (cur is AndroidOverlayScrollPanel overlay)
                {
                    targetScroll = overlay;
                    break;
                }
            }

            if (targetScroll == null || !targetScroll.IsScrollable)
                return false;

            targetScroll.ScrollByDelta(deltaY, animate: true);
            return true;
        }

        // Bố cục trang cuộn tự căn giữa & co giãn mượt theo chiều rộng cửa sổ (Android Overlay Scrollbar)
        protected Panel CreateResponsiveScrollPage(out Panel colPanel)
        {
            var scrollRoot = new AndroidOverlayScrollPanel(this)
            {
                CenterColumnMode = true,
                MaxContentWidth = MaxColWidth,
                BackColor = clrAppBg,
                Dock = DockStyle.Fill
            };
            colPanel = scrollRoot.ContentHost;
            return scrollRoot;
        }

        // Cắt ảnh tỷ lệ trung tâm (Center-Crop) giống Android ImageView CENTER_CROP
        protected Bitmap FitImageCover(Image src, int targetW, int targetH, bool fastPreview = false)
        {
            if (src == null || targetW <= 4 || targetH <= 4) return null;
            try
            {
                float scale = Math.Max((float)targetW / src.Width, (float)targetH / src.Height);
                int drawW = Math.Max(1, (int)Math.Ceiling(src.Width * scale));
                int drawH = Math.Max(1, (int)Math.Ceiling(src.Height * scale));
                int offsetX = (targetW - drawW) / 2;
                int offsetY = (targetH - drawH) / 2;

                Bitmap bmp = new Bitmap(targetW, targetH);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = fastPreview ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = fastPreview ? SmoothingMode.HighSpeed : SmoothingMode.HighQuality;
                    g.PixelOffsetMode = fastPreview ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(offsetX, offsetY, drawW, drawH));
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        // Vẽ Vector Icon nét tròn mềm mại chống lỗi font trên mọi máy Windows
        protected Bitmap CreateVectorIcon(UiIcon icon, Color color, int size = 18)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float stroke = Math.Max(1.6f, size / 10.2f);
                using Pen p = new Pen(color, stroke)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                using SolidBrush b = new SolidBrush(color);

                float s = size;
                switch (icon)
                {
                    case UiIcon.Brand:
                        FillRoundedRect(g, b, s * 0.14f, s * 0.22f, s * 0.72f, s * 0.58f, s * 0.2f);
                        var prevMode = g.CompositingMode;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (SolidBrush hole = new SolidBrush(Color.Transparent))
                            g.FillEllipse(hole, s * 0.35f, s * 0.36f, s * 0.30f, s * 0.30f);
                        g.CompositingMode = prevMode;
                        break;

                    case UiIcon.Feed:
                        DrawRoundedRect(g, p, s * 0.14f, s * 0.14f, s * 0.30f, s * 0.30f, s * 0.08f);
                        DrawRoundedRect(g, p, s * 0.56f, s * 0.14f, s * 0.30f, s * 0.30f, s * 0.08f);
                        DrawRoundedRect(g, p, s * 0.14f, s * 0.56f, s * 0.30f, s * 0.30f, s * 0.08f);
                        DrawRoundedRect(g, p, s * 0.56f, s * 0.56f, s * 0.30f, s * 0.30f, s * 0.08f);
                        break;

                    case UiIcon.Camera:
                        DrawRoundedRect(g, p, s * 0.12f, s * 0.26f, s * 0.76f, s * 0.56f, s * 0.14f);
                        g.DrawLine(p, s * 0.34f, s * 0.26f, s * 0.40f, s * 0.16f);
                        g.DrawLine(p, s * 0.40f, s * 0.16f, s * 0.60f, s * 0.16f);
                        g.DrawLine(p, s * 0.60f, s * 0.16f, s * 0.66f, s * 0.26f);
                        g.DrawEllipse(p, s * 0.35f, s * 0.38f, s * 0.30f, s * 0.30f);
                        break;

                    case UiIcon.Wallet:
                        DrawRoundedRect(g, p, s * 0.12f, s * 0.22f, s * 0.76f, s * 0.58f, s * 0.14f);
                        g.DrawLine(p, s * 0.12f, s * 0.38f, s * 0.88f, s * 0.38f);
                        g.FillEllipse(b, s * 0.65f, s * 0.51f, s * 0.11f, s * 0.11f);
                        break;

                    case UiIcon.Photo:
                        DrawRoundedRect(g, p, s * 0.14f, s * 0.16f, s * 0.72f, s * 0.68f, s * 0.14f);
                        g.FillEllipse(b, s * 0.30f, s * 0.30f, s * 0.13f, s * 0.13f);
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.20f, s * 0.74f),
                            new PointF(s * 0.44f, s * 0.50f),
                            new PointF(s * 0.62f, s * 0.66f),
                            new PointF(s * 0.74f, s * 0.54f),
                            new PointF(s * 0.84f, s * 0.72f)
                        });
                        break;

                    case UiIcon.Users:
                        g.DrawEllipse(p, s * 0.22f, s * 0.18f, s * 0.30f, s * 0.30f);
                        g.DrawArc(p, s * 0.12f, s * 0.54f, s * 0.50f, s * 0.38f, 180, 180);
                        g.DrawArc(p, s * 0.56f, s * 0.22f, s * 0.24f, s * 0.26f, 270, 180);
                        g.DrawArc(p, s * 0.56f, s * 0.56f, s * 0.32f, s * 0.32f, 250, 110);
                        break;

                    case UiIcon.UserPlus:
                        g.DrawEllipse(p, s * 0.18f, s * 0.18f, s * 0.30f, s * 0.30f);
                        g.DrawArc(p, s * 0.10f, s * 0.54f, s * 0.46f, s * 0.36f, 180, 180);
                        g.DrawLine(p, s * 0.74f, s * 0.34f, s * 0.74f, s * 0.62f);
                        g.DrawLine(p, s * 0.60f, s * 0.48f, s * 0.88f, s * 0.48f);
                        break;

                    case UiIcon.Send:
                        g.DrawPolygon(p, new[]
                        {
                            new PointF(s * 0.14f, s * 0.46f),
                            new PointF(s * 0.84f, s * 0.16f),
                            new PointF(s * 0.56f, s * 0.84f),
                            new PointF(s * 0.44f, s * 0.54f)
                        });
                        g.DrawLine(p, s * 0.84f, s * 0.16f, s * 0.44f, s * 0.54f);
                        break;

                    case UiIcon.Clipboard:
                        DrawRoundedRect(g, p, s * 0.20f, s * 0.22f, s * 0.60f, s * 0.64f, s * 0.10f);
                        DrawRoundedRect(g, p, s * 0.35f, s * 0.12f, s * 0.30f, s * 0.16f, s * 0.06f);
                        g.DrawLine(p, s * 0.33f, s * 0.48f, s * 0.67f, s * 0.48f);
                        g.DrawLine(p, s * 0.33f, s * 0.64f, s * 0.58f, s * 0.64f);
                        break;

                    case UiIcon.SwitchCam:
                        g.DrawArc(p, s * 0.18f, s * 0.18f, s * 0.64f, s * 0.64f, 200, 135);
                        g.DrawArc(p, s * 0.18f, s * 0.18f, s * 0.64f, s * 0.64f, 20, 135);
                        g.DrawLines(p, new[] { new PointF(s * 0.66f, s * 0.16f), new PointF(s * 0.80f, s * 0.28f), new PointF(s * 0.64f, s * 0.34f) });
                        g.DrawLines(p, new[] { new PointF(s * 0.34f, s * 0.84f), new PointF(s * 0.20f, s * 0.72f), new PointF(s * 0.36f, s * 0.66f) });
                        break;

                    case UiIcon.Close:
                        g.DrawLine(p, s * 0.26f, s * 0.26f, s * 0.74f, s * 0.74f);
                        g.DrawLine(p, s * 0.74f, s * 0.26f, s * 0.26f, s * 0.74f);
                        break;

                    case UiIcon.Check:
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.20f, s * 0.52f),
                            new PointF(s * 0.42f, s * 0.74f),
                            new PointF(s * 0.80f, s * 0.28f)
                        });
                        break;

                    case UiIcon.Upload:
                        g.DrawLine(p, s * 0.50f, s * 0.66f, s * 0.50f, s * 0.20f);
                        g.DrawLines(p, new[] { new PointF(s * 0.32f, s * 0.38f), new PointF(s * 0.50f, s * 0.20f), new PointF(s * 0.68f, s * 0.38f) });
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.18f, s * 0.62f),
                            new PointF(s * 0.18f, s * 0.82f),
                            new PointF(s * 0.82f, s * 0.82f),
                            new PointF(s * 0.82f, s * 0.62f)
                        });
                        break;

                    case UiIcon.Receipt:
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.22f, s * 0.14f),
                            new PointF(s * 0.78f, s * 0.14f),
                            new PointF(s * 0.78f, s * 0.84f),
                            new PointF(s * 0.64f, s * 0.76f),
                            new PointF(s * 0.50f, s * 0.84f),
                            new PointF(s * 0.36f, s * 0.76f),
                            new PointF(s * 0.22f, s * 0.84f),
                            new PointF(s * 0.22f, s * 0.14f)
                        });
                        g.DrawLine(p, s * 0.34f, s * 0.36f, s * 0.66f, s * 0.36f);
                        g.DrawLine(p, s * 0.34f, s * 0.54f, s * 0.60f, s * 0.54f);
                        break;

                    case UiIcon.Food:
                        g.DrawArc(p, s * 0.16f, s * 0.32f, s * 0.68f, s * 0.48f, 0, 180);
                        g.DrawLine(p, s * 0.14f, s * 0.54f, s * 0.86f, s * 0.54f);
                        g.DrawLine(p, s * 0.34f, s * 0.84f, s * 0.66f, s * 0.84f);
                        g.DrawLine(p, s * 0.38f, s * 0.22f, s * 0.38f, s * 0.38f);
                        g.DrawLine(p, s * 0.62f, s * 0.18f, s * 0.62f, s * 0.38f);
                        break;

                    case UiIcon.Fuel:
                        DrawRoundedRect(g, p, s * 0.20f, s * 0.20f, s * 0.44f, s * 0.64f, s * 0.08f);
                        g.DrawLine(p, s * 0.28f, s * 0.40f, s * 0.56f, s * 0.40f);
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.64f, s * 0.34f),
                            new PointF(s * 0.78f, s * 0.44f),
                            new PointF(s * 0.78f, s * 0.72f),
                            new PointF(s * 0.68f, s * 0.72f)
                        });
                        break;

                    case UiIcon.Shirt:
                        g.DrawPolygon(p, new[]
                        {
                            new PointF(s * 0.34f, s * 0.18f),
                            new PointF(s * 0.66f, s * 0.18f),
                            new PointF(s * 0.86f, s * 0.36f),
                            new PointF(s * 0.74f, s * 0.50f),
                            new PointF(s * 0.66f, s * 0.42f),
                            new PointF(s * 0.66f, s * 0.82f),
                            new PointF(s * 0.34f, s * 0.82f),
                            new PointF(s * 0.34f, s * 0.42f),
                            new PointF(s * 0.26f, s * 0.50f),
                            new PointF(s * 0.14f, s * 0.36f)
                        });
                        break;

                    case UiIcon.Home:
                        g.DrawLines(p, new[] { new PointF(s * 0.14f, s * 0.48f), new PointF(s * 0.50f, s * 0.18f), new PointF(s * 0.86f, s * 0.48f) });
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.24f, s * 0.42f),
                            new PointF(s * 0.24f, s * 0.82f),
                            new PointF(s * 0.76f, s * 0.82f),
                            new PointF(s * 0.76f, s * 0.42f)
                        });
                        break;

                    case UiIcon.Cart:
                        DrawRoundedRect(g, p, s * 0.20f, s * 0.34f, s * 0.60f, s * 0.50f, s * 0.10f);
                        g.DrawArc(p, s * 0.34f, s * 0.16f, s * 0.32f, s * 0.34f, 180, 180);
                        break;

                    case UiIcon.Book:
                        DrawRoundedRect(g, p, s * 0.18f, s * 0.18f, s * 0.64f, s * 0.64f, s * 0.10f);
                        g.DrawLine(p, s * 0.34f, s * 0.18f, s * 0.34f, s * 0.82f);
                        g.DrawLine(p, s * 0.46f, s * 0.38f, s * 0.68f, s * 0.38f);
                        break;

                    case UiIcon.ChevronDown:
                        g.DrawLines(p, new[] { new PointF(s * 0.24f, s * 0.38f), new PointF(s * 0.50f, s * 0.64f), new PointF(s * 0.76f, s * 0.38f) });
                        break;

                    case UiIcon.ChevronUp:
                        g.DrawLines(p, new[] { new PointF(s * 0.24f, s * 0.62f), new PointF(s * 0.50f, s * 0.36f), new PointF(s * 0.76f, s * 0.62f) });
                        break;

                    case UiIcon.ChevronLeft:
                        g.DrawLines(p, new[] { new PointF(s * 0.62f, s * 0.22f), new PointF(s * 0.34f, s * 0.50f), new PointF(s * 0.62f, s * 0.78f) });
                        break;

                    case UiIcon.Moon:
                        using (GraphicsPath moonPath = new GraphicsPath())
                        {
                            moonPath.AddArc(s * 0.14f, s * 0.14f, s * 0.72f, s * 0.72f, 268.8f, -267.6f);
                            moonPath.AddArc(s * 0.42f, s * 0.06f, s * 0.52f, s * 0.52f, 46.2f, 177.6f);
                            moonPath.CloseFigure();
                            g.DrawPath(p, moonPath);
                        }
                        break;

                    case UiIcon.Sun:
                        g.DrawEllipse(p, s * 0.32f, s * 0.32f, s * 0.36f, s * 0.36f);
                        for (int i = 0; i < 8; i++)
                        {
                            double ang = i * Math.PI / 4.0;
                            float cos = (float)Math.Cos(ang);
                            float sin = (float)Math.Sin(ang);
                            g.DrawLine(p,
                                s * (0.50f + 0.29f * cos), s * (0.50f + 0.29f * sin),
                                s * (0.50f + 0.39f * cos), s * (0.50f + 0.39f * sin));
                        }
                        break;

                    case UiIcon.Eye:
                    case UiIcon.EyeOff:
                        using (GraphicsPath eyePath = new GraphicsPath())
                        {
                            eyePath.AddBezier(
                                new PointF(s * 0.12f, s * 0.50f),
                                new PointF(s * 0.30f, s * 0.22f),
                                new PointF(s * 0.70f, s * 0.22f),
                                new PointF(s * 0.88f, s * 0.50f));
                            eyePath.AddBezier(
                                new PointF(s * 0.88f, s * 0.50f),
                                new PointF(s * 0.70f, s * 0.78f),
                                new PointF(s * 0.30f, s * 0.78f),
                                new PointF(s * 0.12f, s * 0.50f));
                            eyePath.CloseFigure();
                            g.DrawPath(p, eyePath);
                        }
                        g.DrawEllipse(p, s * 0.39f, s * 0.39f, s * 0.22f, s * 0.22f);
                        if (icon == UiIcon.EyeOff)
                        {
                            g.DrawLine(p, s * 0.18f, s * 0.18f, s * 0.82f, s * 0.82f);
                        }
                        break;

                    case UiIcon.Heart:
                    case UiIcon.HeartFilled:
                        using (GraphicsPath heartPath = new GraphicsPath())
                        {
                            heartPath.AddBezier(
                                new PointF(s * 0.50f, s * 0.31f),
                                new PointF(s * 0.42f, s * 0.14f),
                                new PointF(s * 0.14f, s * 0.18f),
                                new PointF(s * 0.15f, s * 0.43f));
                            heartPath.AddBezier(
                                new PointF(s * 0.15f, s * 0.43f),
                                new PointF(s * 0.16f, s * 0.62f),
                                new PointF(s * 0.38f, s * 0.74f),
                                new PointF(s * 0.50f, s * 0.84f));
                            heartPath.AddBezier(
                                new PointF(s * 0.50f, s * 0.84f),
                                new PointF(s * 0.62f, s * 0.74f),
                                new PointF(s * 0.84f, s * 0.62f),
                                new PointF(s * 0.85f, s * 0.43f));
                            heartPath.AddBezier(
                                new PointF(s * 0.85f, s * 0.43f),
                                new PointF(s * 0.86f, s * 0.18f),
                                new PointF(s * 0.58f, s * 0.14f),
                                new PointF(s * 0.50f, s * 0.31f));
                            heartPath.CloseFigure();
                            if (icon == UiIcon.HeartFilled)
                                g.FillPath(b, heartPath);
                            else
                                g.DrawPath(p, heartPath);
                        }
                        break;

                    case UiIcon.ArrowRight:
                        g.DrawLine(p, s * 0.20f, s * 0.50f, s * 0.78f, s * 0.50f);
                        g.DrawLines(p, new[]
                        {
                            new PointF(s * 0.54f, s * 0.26f),
                            new PointF(s * 0.78f, s * 0.50f),
                            new PointF(s * 0.54f, s * 0.74f)
                        });
                        break;

                    case UiIcon.Chat:
                        using (GraphicsPath chatPath = new GraphicsPath())
                        {
                            float left = s * 0.14f, top = s * 0.18f, right = s * 0.86f, bottom = s * 0.70f;
                            float d = s * 0.20f;
                            chatPath.AddArc(left, top, d, d, 180, 90);
                            chatPath.AddArc(right - d, top, d, d, 270, 90);
                            chatPath.AddArc(right - d, bottom - d, d, d, 0, 90);
                            chatPath.AddLine(s * 0.48f, bottom, s * 0.26f, s * 0.85f);
                            chatPath.AddLine(s * 0.26f, s * 0.85f, s * 0.30f, bottom);
                            chatPath.AddArc(left, bottom - d, d, d, 90, 90);
                            chatPath.CloseFigure();
                            g.DrawPath(p, chatPath);
                        }
                        g.FillEllipse(b, s * 0.31f, s * 0.41f, s * 0.08f, s * 0.08f);
                        g.FillEllipse(b, s * 0.46f, s * 0.41f, s * 0.08f, s * 0.08f);
                        g.FillEllipse(b, s * 0.61f, s * 0.41f, s * 0.08f, s * 0.08f);
                        break;

                    case UiIcon.Edit:
                        g.DrawPolygon(p, new[]
                        {
                            new PointF(s * 0.18f, s * 0.82f),
                            new PointF(s * 0.22f, s * 0.62f),
                            new PointF(s * 0.68f, s * 0.16f),
                            new PointF(s * 0.84f, s * 0.32f),
                            new PointF(s * 0.38f, s * 0.78f)
                        });
                        g.DrawLine(p, s * 0.58f, s * 0.26f, s * 0.74f, s * 0.42f);
                        break;

                    case UiIcon.IdBadge:
                        DrawRoundedRect(g, p, s * 0.12f, s * 0.20f, s * 0.76f, s * 0.60f, s * 0.12f);
                        g.DrawEllipse(p, s * 0.23f, s * 0.33f, s * 0.18f, s * 0.18f);
                        g.DrawArc(p, s * 0.19f, s * 0.55f, s * 0.26f, s * 0.20f, 180, 180);
                        g.DrawLine(p, s * 0.53f, s * 0.40f, s * 0.77f, s * 0.40f);
                        g.DrawLine(p, s * 0.53f, s * 0.56f, s * 0.72f, s * 0.56f);
                        break;

                    case UiIcon.Trash:
                        g.DrawLine(p, s * 0.20f, s * 0.28f, s * 0.80f, s * 0.28f);
                        DrawRoundedRect(g, p, s * 0.37f, s * 0.15f, s * 0.26f, s * 0.13f, s * 0.04f);
                        g.DrawPolygon(p, new[]
                        {
                            new PointF(s * 0.27f, s * 0.28f),
                            new PointF(s * 0.73f, s * 0.28f),
                            new PointF(s * 0.68f, s * 0.84f),
                            new PointF(s * 0.32f, s * 0.84f)
                        });
                        g.DrawLine(p, s * 0.43f, s * 0.42f, s * 0.44f, s * 0.72f);
                        g.DrawLine(p, s * 0.57f, s * 0.42f, s * 0.56f, s * 0.72f);
                        break;

                    case UiIcon.Reset:
                        g.DrawArc(p, s * 0.18f, s * 0.18f, s * 0.64f, s * 0.64f, -35, 290);
                        g.DrawLine(p, s * 0.76f, s * 0.18f, s * 0.78f, s * 0.38f);
                        g.DrawLine(p, s * 0.58f, s * 0.36f, s * 0.78f, s * 0.38f);
                        break;

                    default:
                        g.DrawPolygon(p, new[]
                        {
                            new PointF(s * 0.18f, s * 0.48f),
                            new PointF(s * 0.48f, s * 0.18f),
                            new PointF(s * 0.80f, s * 0.18f),
                            new PointF(s * 0.80f, s * 0.50f),
                            new PointF(s * 0.50f, s * 0.80f)
                        });
                        g.FillEllipse(b, s * 0.60f, s * 0.28f, s * 0.10f, s * 0.10f);
                        break;
                }
            }
            return bmp;
        }

        private static void DrawRoundedRect(Graphics g, Pen pen, float x, float y, float w, float h, float r)
        {
            using GraphicsPath path = CreateRoundedPath(x, y, w, h, r);
            g.DrawPath(pen, path);
        }

        private static void FillRoundedRect(Graphics g, Brush brush, float x, float y, float w, float h, float r)
        {
            using GraphicsPath path = CreateRoundedPath(x, y, w, h, r);
            g.FillPath(brush, path);
        }

        protected static GraphicsPath CreateRoundedPath(float x, float y, float w, float h, float r)
        {
            float d = Math.Max(1f, Math.Min(r * 2f, Math.Min(w, h)));
            GraphicsPath path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected static void AttachControlImageDisposal(Control ctrl)
        {
            if (ctrl == null) return;

            static Image GetControlImage(Control c) => c switch
            {
                PictureBox pb => pb.Image,
                Guna2GradientButton gb => gb.Image,
                Guna2Button btn => btn.Image,
                ButtonBase bb => bb.Image,
                _ => null
            };

            static void ClearControlImage(Control c)
            {
                switch (c)
                {
                    case PictureBox pb: pb.Image = null; break;
                    case Guna2GradientButton gb: gb.Image = null; break;
                    case Guna2Button btn: btn.Image = null; break;
                    case ButtonBase bb: bb.Image = null; break;
                }
            }

            Image capturedImg = GetControlImage(ctrl);
            ctrl.Disposed += (s, e) =>
            {
                try
                {
                    Image current = GetControlImage(ctrl);
                    ClearControlImage(ctrl);
                    current?.Dispose();
                }
                catch { }
                try { capturedImg?.Dispose(); } catch { }
            };
        }

        protected static void SetControlFont(Control ctrl, Font newFont)
        {
            if (ctrl == null || newFont == null) return;
            Font old = ctrl.Font;
            ctrl.Font = newFont;
            if (old != null &&
                !ReferenceEquals(old, newFont) &&
                !ReferenceEquals(old, SystemFonts.DefaultFont) &&
                !ReferenceEquals(old, Control.DefaultFont) &&
                !ReferenceEquals(old, ctrl.Parent?.Font))
            {
                try { old.Dispose(); } catch { }
            }
        }

        protected Guna2Panel MakeSoftIconBadge(UiIcon icon, int x, int y, int boxSize, int radius, Color bgFill, Color iconColor)
        {
            var badge = new Guna2Panel
            {
                Location = new Point(x, y),
                Size = new Size(boxSize, boxSize),
                BorderRadius = radius,
                FillColor = bgFill,
                BackColor = Color.Transparent,
                UseTransparentBackground = true
            };
            int icoSz = Math.Max(14, (int)(boxSize * 0.52f));
            var pic = new PictureBox
            {
                Size = new Size(icoSz, icoSz),
                Location = new Point((boxSize - icoSz) / 2, (boxSize - icoSz) / 2),
                Image = CreateVectorIcon(icon, iconColor, icoSz),
                SizeMode = PictureBoxSizeMode.CenterImage,
                BackColor = Color.Transparent,
                Enabled = false
            };
            AttachControlImageDisposal(pic);
            badge.Controls.Add(pic);
            return badge;
        }

        protected Label MakeLabel(string text, int x, int y, float size, FontStyle style, Color color, int maxWidth = 0, int lines = 1)
        {
            Font chosenFont = style == FontStyle.Bold
                ? FontMedium(size)
                : new Font("Segoe UI", size, style);

            var lbl = new Label
            {
                Text = text,
                Location = new Point(x, y),
                Font = chosenFont,
                ForeColor = color,
                UseMnemonic = false,
                BackColor = Color.Transparent
            };

            if (maxWidth > 0)
            {
                int lineH = TextRenderer.MeasureText("Ág", chosenFont).Height;
                int safeHeight = lineH * Math.Max(1, lines) + 4;
                lbl.AutoSize = false;
                lbl.Size = new Size(maxWidth, safeHeight);
                lbl.AutoEllipsis = true;
                lbl.TextAlign = ContentAlignment.TopLeft;
            }
            else
            {
                lbl.AutoSize = true;
            }
            return lbl;
        }

        protected int MeasurePillBtnWidth(string text, float fontSize = 8.8F, int radius = 16, bool hasIcon = false, int iconPx = 16)
        {
            using Font f = FontMedium(fontSize);
            int textW = TextRenderer.MeasureText(text ?? "", f, new Size(2400, 200), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            int iconExtra = hasIcon ? (iconPx + 12) : 0;
            int sidePad = Math.Max(38, radius + 20);
            return textW + iconExtra + sidePad;
        }

        protected Guna2Button MakeBtn(string text, int x, int y, int w, int h, int radius, Color fill, Color fore, Color border, int borderThick = 1, float fontSize = 8.8F)
        {
            return ConfigureStyledButton(new Guna2Button(), text, x, y, w, h, radius, fill, fore, border, borderThick, fontSize);
        }

        private T ConfigureStyledButton<T>(T btn, string text, int x, int y, int w, int h, int radius, Color fill, Color fore, Color border, int borderThick, float fontSize) where T : Guna2Button
        {
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(w, h);
            btn.BorderRadius = radius;
            btn.FillColor = fill;
            btn.ForeColor = fore;
            btn.BorderColor = border;
            btn.BorderThickness = borderThick;
            btn.Font = FontMedium(fontSize);
            btn.TextOffset = Point.Empty;
            btn.Padding = Padding.Empty;
            btn.BackColor = Color.Transparent;
            btn.UseTransparentBackground = true;
            btn.AutoRoundedCorners = false;
            btn.Cursor = Cursors.Hand;
            btn.DisabledState.FillColor = clrAppBg;
            btn.DisabledState.ForeColor = clrTextMuted;
            btn.DisabledState.BorderColor = clrBorderLight;
            return btn;
        }

        protected void AttachBtnIcon(Guna2Button btn, UiIcon icon, Color color, int iconPx = 16)
        {
            Image old = btn.Image;
            btn.Image = CreateVectorIcon(icon, color, iconPx);
            btn.ImageSize = new Size(iconPx, iconPx);
            btn.ImageAlign = HorizontalAlignment.Center;
            btn.ImageOffset = new Point(-2, 0);
            btn.TextOffset = new Point(2, 0);
            old?.Dispose();
        }

        protected Guna2TextBox MakeTextBox(string text, string placeholder, int x, int y, int w, int h, Color parentBg, bool isBold = false)
        {
            var tb = new Guna2TextBox
            {
                Text = text,
                PlaceholderText = placeholder,
                PlaceholderForeColor = clrTextMuted,
                Location = new Point(x, y),
                Size = new Size(w, h),
                BorderRadius = 12,
                FillColor = clrInputBg,
                BackColor = parentBg,
                BorderColor = clrBorderLight,
                ForeColor = clrTextMain,
                Font = isBold ? FontMedium(9.2F) : FontRegular(9.2F),
                TextOffset = new Point(6, 0)
            };
            tb.HoverState.BorderColor = clrSoftGreenBorder;
            tb.FocusedState.BorderColor = clrPrimaryGreen;
            tb.FocusedState.FillColor = clrCardBg;
            return tb;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        private const int WM_SETREDRAW = 0x000B;
        private const uint RDW_INVALIDATE = 0x0001;
        private const uint RDW_ERASE = 0x0004;
        private const uint RDW_ALLCHILDREN = 0x0080;
        private const uint RDW_UPDATENOW = 0x0100;

        private readonly HashSet<IntPtr> redrawSuspendedHandles = new HashSet<IntPtr>();

        protected void RunWithoutRedraw(Control target, Action action, bool performLayout = true)
        {
            if (action == null) return;
            if (target == null || target.IsDisposed)
            {
                action();
                return;
            }

            if (!target.IsHandleCreated)
            {
                target.SuspendLayout();
                try
                {
                    action();
                }
                finally
                {
                    target.ResumeLayout(performLayout);
                }
                return;
            }

            IntPtr handle = target.Handle;
            bool acquired = redrawSuspendedHandles.Add(handle);
            if (acquired)
            {
                SendMessage(handle, WM_SETREDRAW, 0, 0);
            }
            target.SuspendLayout();
            try
            {
                action();
            }
            finally
            {
                target.ResumeLayout(performLayout);
                if (acquired)
                {
                    redrawSuspendedHandles.Remove(handle);
                    if (!target.IsDisposed && target.IsHandleCreated)
                    {
                        SendMessage(target.Handle, WM_SETREDRAW, 1, 0);
                        RedrawWindow(
                            target.Handle,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            RDW_ERASE | RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                    }
                }
            }
        }

        private Guna2ControlBox btnWinMin, btnWinMax, btnWinClose;
        private Label lblBrand;

        private sealed class ChildEdgeRedirector : NativeWindow
        {
            private readonly Client owner;
            private readonly Control target;

            public ChildEdgeRedirector(Client owner, Control target)
            {
                this.owner = owner;
                this.target = target;
                if (target.IsHandleCreated) AssignHandle(target.Handle);
                target.HandleCreated += OnHandleCreated;
                target.HandleDestroyed += OnHandleDestroyed;
            }

            private void OnHandleCreated(object sender, EventArgs e) => AssignHandle(target.Handle);
            private void OnHandleDestroyed(object sender, EventArgs e) => ReleaseHandle();

            protected override void WndProc(ref Message m)
            {
                const int WM_NCHITTEST = 0x84;
                const int HTTRANSPARENT = -1;
                if (m.Msg == WM_NCHITTEST && owner != null && !owner.IsDisposed && owner.WindowState == FormWindowState.Normal)
                {
                    int lp = m.LParam.ToInt32();
                    Point screenPt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                    if (owner.GetResizeHitTest(screenPt) != 0)
                    {
                        m.Result = (IntPtr)HTTRANSPARENT;
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        protected void AttachEdgeResizeRedirector(Control ctrl)
        {
            if (ctrl == null) return;
            _ = new ChildEdgeRedirector(this, ctrl);
        }

        private int GetResizeHitTest(Point screenPt)
        {
            if (this.WindowState != FormWindowState.Normal) return 0;

            Point pt = this.PointToClient(screenPt);
            int w = this.ClientSize.Width;
            int h = this.ClientSize.Height;
            const int edgeGrip = 8;
            const int cornerGrip = 18;

            const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                      HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

            bool nearLeft = pt.X <= edgeGrip;
            bool nearRight = pt.X >= w - edgeGrip;
            bool nearTop = pt.Y <= edgeGrip;
            bool nearBottom = pt.Y >= h - edgeGrip;

            bool inCornerLeft = pt.X <= cornerGrip;
            bool inCornerRight = pt.X >= w - cornerGrip;
            bool inCornerTop = pt.Y <= cornerGrip;
            bool inCornerBottom = pt.Y >= h - cornerGrip;

            if ((nearLeft && inCornerTop) || (nearTop && inCornerLeft)) return HTTOPLEFT;
            if ((nearRight && inCornerTop) || (nearTop && inCornerRight)) return HTTOPRIGHT;
            if ((nearLeft && inCornerBottom) || (nearBottom && inCornerLeft)) return HTBOTTOMLEFT;
            if ((nearRight && inCornerBottom) || (nearBottom && inCornerRight)) return HTBOTTOMRIGHT;

            if (nearLeft) return HTLEFT;
            if (nearRight) return HTRIGHT;
            if (nearTop) return HTTOP;
            if (nearBottom) return HTBOTTOM;

            return 0;
        }

        private void BeginDragWindowFromHeader(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (GetResizeHitTest(Cursor.Position) != 0) return;
            ReleaseCapture();
            SendMessage(this.Handle, 0xA1, 0x2, 0);
        }

        private void SetupPhoneShell()
        {
            this.Controls.Clear();
            var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1440, 900);
            int initW = Math.Clamp(560, 420, Math.Max(420, workArea.Width - 60));
            int initH = Math.Clamp(workArea.Height - 56, 640, 900);

            this.FormBorderStyle = FormBorderStyle.None;
            this.Size = new Size(initW, initH);
            this.MinimumSize = new Size(445, 580);
            this.MaximizedBounds = workArea;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = CurrentTheme.BorderWindow;
            this.Padding = new Padding(3);
            this.ResizeRedraw = true;

            borderlessForm = new Guna2BorderlessForm
            {
                ContainerControl = this,
                BorderRadius = 20,
                ResizeForm = false,
                DragForm = false,
                HasFormShadow = true
            };

            this.Resize += (s, e) =>
            {
                if (this.WindowState == FormWindowState.Minimized) return;

                bool isMax = this.WindowState == FormWindowState.Maximized;
                int targetPad = isMax ? 0 : 3;
                if (this.Padding.All != targetPad)
                    this.Padding = new Padding(targetPad);
                if (borderlessForm != null)
                {
                    int targetRad = isMax ? 0 : 20;
                    if (borderlessForm.BorderRadius != targetRad)
                        borderlessForm.BorderRadius = targetRad;
                }

                if (activeTabs.Count > 1 && !IsSplitModeCapable)
                {
                    CollapseToSingleMostRecentTab();
                }

                LayoutHeaderControls();
                LayoutBottomNavButtons();

                if (pnlDrawerBackdrop != null && pnlMainContainer != null && pnlDrawerBackdrop.Visible)
                {
                    pnlDrawerBackdrop.Bounds = pnlMainContainer.Bounds;
                }
            };

            pnlHeader = new BufferedGunaPanel
            {
                Dock = DockStyle.Top,
                Height = 58,
                FillColor = clrCardBg,
                BackColor = clrCardBg,
                UseTransparentBackground = false
            };
            pnlHeaderDivider = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = clrBorderLight };
            pnlHeader.Controls.Add(pnlHeaderDivider);

            pnlLogoBadge = new Guna2GradientPanel
            {
                Location = new Point(14, 13),
                Size = new Size(32, 32),
                BorderRadius = 10,
                FillColor = CurrentTheme.AccentPrimary,
                FillColor2 = CurrentTheme.AccentSecondary,
                GradientMode = LinearGradientMode.ForwardDiagonal,
                BackColor = Color.Transparent,
                UseTransparentBackground = true
            };
            picLogoIcon = new PictureBox
            {
                Size = new Size(18, 18),
                Location = new Point(7, 7),
                Image = CreateVectorIcon(UiIcon.Brand, Color.White, 18),
                SizeMode = PictureBoxSizeMode.CenterImage,
                BackColor = Color.Transparent,
                Enabled = false
            };
            AttachControlImageDisposal(picLogoIcon);
            pnlLogoBadge.Controls.Add(picLogoIcon);

            lblBrand = new Label
            {
                Text = "PocketLog",
                Location = new Point(54, 17),
                AutoSize = true,
                UseMnemonic = false,
                Font = FontBold(11.2F),
                ForeColor = clrTextMain,
                BackColor = Color.Transparent
            };
            pnlHeader.Controls.Add(pnlLogoBadge);
            pnlHeader.Controls.Add(lblBrand);

            pnlHeader.MouseDown += BeginDragWindowFromHeader;
            pnlLogoBadge.MouseDown += BeginDragWindowFromHeader;
            lblBrand.MouseDown += BeginDragWindowFromHeader;

            // Chip tài khoản mềm mại (bấm vào để mở menu đổi tên, đổi ID, đổi avatar)
            pnlHeaderUserChip = new Guna2Panel
            {
                Location = new Point(150, 12),
                Size = new Size(132, 34),
                BorderRadius = 17,
                FillColor = clrSoftGreenBg,
                BorderColor = clrSoftGreenBorder,
                BorderThickness = 1,
                Visible = false,
                BackColor = Color.Transparent,
                UseTransparentBackground = true,
                Cursor = Cursors.Hand
            };
            avtHeaderUser = new Guna2CircleButton
            {
                Text = "U",
                Size = new Size(26, 26),
                Location = new Point(4, 4),
                FillColor = clrPrimaryGreen,
                ForeColor = clrPrimaryGreen,
                Font = FontBold(8F),
                Padding = Padding.Empty,
                TextOffset = Point.Empty,
                UseTransparentBackground = true,
                BackColor = Color.Transparent,
                TabStop = false,
                Cursor = Cursors.Hand
            };
            avtHeaderUser.PressedDepth = 0;
            avtHeaderUser.PressedColor = Color.Transparent;
            avtHeaderUser.Paint += (s, e) =>
            {
                Font f = GetCachedPaintFont(8.2F, FontStyle.Bold);
                PaintCircularAvatar(
                    e.Graphics,
                    new RectangleF(0f, 0f, avtHeaderUser.Width, avtHeaderUser.Height),
                    currentAvatarImage,
                    avtHeaderUser.Text,
                    clrPrimaryGreen,
                    f);
            };
            lblHeaderUser = new Label
            {
                Text = "",
                Location = new Point(34, 4),
                Size = new Size(92, 26),
                Font = FontMedium(8.5F),
                ForeColor = isDarkMode ? clrAccentSecondary : clrPrimaryGreen,
                UseMnemonic = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            pnlHeaderUserChip.Paint += (s, e) =>
            {
                if (pnlHeaderUserChip.Width < 40) return;
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color chevColor = isDarkMode ? clrAccentSecondary : clrPrimaryGreen;
                using var pen = new Pen(chevColor, 1.6f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                float cx = pnlHeaderUserChip.Width - 13f;
                float cy = pnlHeaderUserChip.Height / 2f;
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 3.5f, cy - 1.5f),
                    new PointF(cx, cy + 2f),
                    new PointF(cx + 3.5f, cy - 1.5f)
                });
            };
            void UpdateHeaderChipHover(bool hovered)
            {
                if (isHeaderUserHovered == hovered || pnlHeaderUserChip == null || pnlHeaderUserChip.IsDisposed)
                    return;
                isHeaderUserHovered = hovered;
                pnlHeaderUserChip.FillColor = hovered
                    ? BlendControlColor(clrSoftGreenBg, clrPrimaryGreen, isDarkMode ? 0.22f : 0.10f)
                    : clrSoftGreenBg;
                pnlHeaderUserChip.BorderColor = hovered ? clrPrimaryGreen : clrSoftGreenBorder;
            }
            pnlHeaderUserChip.MouseEnter += (s, e) => UpdateHeaderChipHover(true);
            avtHeaderUser.MouseEnter += (s, e) => UpdateHeaderChipHover(true);
            lblHeaderUser.MouseEnter += (s, e) => UpdateHeaderChipHover(true);
            pnlHeaderUserChip.MouseLeave += (s, e) =>
            {
                if (!pnlHeaderUserChip.ClientRectangle.Contains(pnlHeaderUserChip.PointToClient(Cursor.Position)))
                    UpdateHeaderChipHover(false);
            };
            avtHeaderUser.MouseLeave += (s, e) =>
            {
                if (!pnlHeaderUserChip.ClientRectangle.Contains(pnlHeaderUserChip.PointToClient(Cursor.Position)))
                    UpdateHeaderChipHover(false);
            };
            lblHeaderUser.MouseLeave += (s, e) =>
            {
                if (!pnlHeaderUserChip.ClientRectangle.Contains(pnlHeaderUserChip.PointToClient(Cursor.Position)))
                    UpdateHeaderChipHover(false);
            };
            pnlHeaderUserChip.Click += (s, e) => ToggleUserProfileMenu();
            avtHeaderUser.Click += (s, e) => ToggleUserProfileMenu();
            lblHeaderUser.Click += (s, e) => ToggleUserProfileMenu();
            uiToolTip.SetToolTip(pnlHeaderUserChip, "Bấm để đổi tên, đổi ID hoặc đổi avatar");
            uiToolTip.SetToolTip(avtHeaderUser, "Bấm để đổi tên, đổi ID hoặc đổi avatar");
            uiToolTip.SetToolTip(lblHeaderUser, "Bấm để đổi tên, đổi ID hoặc đổi avatar");

            pnlHeaderUserChip.Controls.Add(avtHeaderUser);
            pnlHeaderUserChip.Controls.Add(lblHeaderUser);
            pnlHeader.Controls.Add(pnlHeaderUserChip);

            int logoutW = Math.Max(96, MeasurePillBtnWidth("Đăng xuất", 8.5F, 17));
            btnLogoutTop = MakeBtn("Đăng xuất", 268, 12, logoutW, 34, 17, clrAppBg, clrIndigo, Color.Transparent, 0, 8.5F);
            btnLogoutTop.HoverState.FillColor = clrSoftRedBg;
            btnLogoutTop.HoverState.ForeColor = clrRedDanger;
            btnLogoutTop.Visible = false;
            btnLogoutTop.Click += (s, e) => DisconnectAndLogout();
            pnlHeader.Controls.Add(btnLogoutTop);

            btnThemeToggle = MakeBtn("", 320, 12, 34, 34, 17, clrAppBg, clrIndigo, clrBorderLight, 1, 8.5F);
            btnThemeToggle.ImageAlign = HorizontalAlignment.Center;
            btnThemeToggle.ImageOffset = Point.Empty;
            btnThemeToggle.TextOffset = Point.Empty;
            AttachControlImageDisposal(btnThemeToggle);
            btnThemeToggle.Click += (s, e) => ToggleThemeMode();
            pnlHeader.Controls.Add(btnThemeToggle);

            btnWinMin = new Guna2ControlBox
            {
                ControlBoxType = Guna.UI2.WinForms.Enums.ControlBoxType.MinimizeBox,
                Size = new Size(32, 30),
                FillColor = clrAppBg,
                IconColor = clrTextMain,
                BorderRadius = 10,
                UseTransparentBackground = true
            };
            btnWinMax = new Guna2ControlBox
            {
                ControlBoxType = Guna.UI2.WinForms.Enums.ControlBoxType.MaximizeBox,
                Size = new Size(32, 30),
                FillColor = clrAppBg,
                IconColor = clrTextMain,
                BorderRadius = 10,
                UseTransparentBackground = true
            };
            btnWinClose = new Guna2ControlBox
            {
                Size = new Size(32, 30),
                FillColor = clrAppBg,
                IconColor = clrTextMain,
                BorderRadius = 10,
                UseTransparentBackground = true,
                HoverState = { FillColor = clrRedDanger, IconColor = Color.White }
            };

            EventHandler toggleMax = (s, e) =>
            {
                if (this.WindowState == FormWindowState.Normal)
                {
                    this.MaximizedBounds = Screen.FromControl(this).WorkingArea;
                    this.WindowState = FormWindowState.Maximized;
                }
                else
                {
                    this.WindowState = FormWindowState.Normal;
                }
            };
            pnlHeader.Resize += (s, e) => LayoutHeaderControls();
            pnlHeader.DoubleClick += toggleMax;
            lblBrand.DoubleClick += toggleMax;

            pnlHeader.Controls.AddRange(new Control[] { btnWinMin, btnWinMax, btnWinClose });
            LayoutHeaderControls();

            // Thanh điều hướng đáy nổi (Floating Capsule) phong cách Android Modern
            pnlBottomNav = new Guna2Panel
            {
                Dock = DockStyle.Bottom,
                Height = 82,
                FillColor = clrAppBg,
                BackColor = clrAppBg,
                Visible = false,
                UseTransparentBackground = false
            };
            pnlBottomNav.Paint += PaintFloatingBottomNavCapsule;

            btnTabFeed = ConfigureStyledButton(new GradientPillButton(), "Bảng tin", 14, 16, 114, 48, 22, Color.Transparent, clrTextMuted, Color.Transparent, 0, 9.2F);
            btnTabCamera = ConfigureStyledButton(new GradientPillButton(), "Chụp ảnh", 136, 16, 114, 48, 22, Color.Transparent, clrTextMuted, Color.Transparent, 0, 9.2F);
            btnTabExpense = ConfigureStyledButton(new GradientPillButton(), "Chi tiêu", 258, 16, 114, 48, 22, Color.Transparent, clrTextMuted, Color.Transparent, 0, 9.2F);

            btnTabFeed.Click += (s, e) => HandleBottomTabClick("FEED");
            btnTabCamera.Click += (s, e) => HandleBottomTabClick("CAMERA");
            btnTabExpense.Click += (s, e) => HandleBottomTabClick("EXPENSE");

            lblSplitModeHint = new Label
            {
                Text = "",
                AutoSize = false,
                UseMnemonic = false,
                AutoEllipsis = true,
                Font = FontMedium(8.2F),
                ForeColor = clrTextMuted,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                Visible = false
            };

            pnlBottomNav.Resize += (s, e) => LayoutBottomNavButtons();
            pnlBottomNav.Controls.AddRange(new Control[] { lblSplitModeHint, btnTabFeed, btnTabCamera, btnTabExpense });

            pnlMainContainer = new BufferedGunaPanel
            {
                Dock = DockStyle.Fill,
                FillColor = clrAppBg,
                BackColor = clrAppBg,
                UseTransparentBackground = false
            };

            this.Controls.Add(pnlMainContainer);
            this.Controls.Add(pnlHeader);
            this.Controls.Add(pnlBottomNav);

            AttachEdgeResizeRedirector(pnlHeader);
            AttachEdgeResizeRedirector(pnlLogoBadge);
            AttachEdgeResizeRedirector(btnThemeToggle);
            AttachEdgeResizeRedirector(btnLogoutTop);
            AttachEdgeResizeRedirector(pnlHeaderUserChip);
            AttachEdgeResizeRedirector(pnlBottomNav);
            AttachEdgeResizeRedirector(btnTabFeed);
            AttachEdgeResizeRedirector(btnTabCamera);
            AttachEdgeResizeRedirector(btnTabExpense);
            AttachEdgeResizeRedirector(lblSplitModeHint);
            AttachEdgeResizeRedirector(pnlMainContainer);

            SetupFriendsDrawer();
            AttachEdgeResizeRedirector(pnlDrawerBackdrop);
            AttachEdgeResizeRedirector(pnlFriendsDrawer);
            LayoutBottomNavButtons();
            ApplyShellTheme();
        }

        private void LayoutHeaderControls()
        {
            if (pnlHeader == null || btnWinClose == null) return;
            int w = pnlHeader.ClientSize.Width;

            btnWinClose.Location = new Point(w - 36, 14);
            btnWinMax.Location = new Point(w - 70, 14);
            btnWinMin.Location = new Point(w - 104, 14);

            if (btnThemeToggle != null)
            {
                btnThemeToggle.Size = new Size(34, 34);
                btnThemeToggle.Location = new Point(btnWinMin.Left - 38, 12);
            }

            if (pnlLogoBadge != null)
            {
                pnlLogoBadge.Location = new Point(12, 13);
            }

            if (lblBrand != null)
            {
                Size brandSz = TextRenderer.MeasureText(lblBrand.Text ?? "", lblBrand.Font);
                int brandW = brandSz.Width + 4;
                int brandH = Math.Max(22, brandSz.Height + 2);
                lblBrand.AutoSize = false;
                lblBrand.TextAlign = ContentAlignment.MiddleLeft;
                lblBrand.Location = new Point(50, Math.Max(10, (pnlHeader.Height - brandH) / 2));
                lblBrand.Size = new Size(brandW, brandH);
            }

            int rightAnchorForAuth = btnThemeToggle != null ? btnThemeToggle.Left : btnWinMin.Left;
            int minLeft = (lblBrand != null ? lblBrand.Right : 156) + 4;

            int desiredLogoutW = Math.Max(96, MeasurePillBtnWidth(btnLogoutTop?.Text ?? "Đăng xuất", 8.5F, 17));
            int maxLogoutW = Math.Max(74, rightAnchorForAuth - minLeft - 5);
            int logoutW = Math.Min(desiredLogoutW, maxLogoutW);
            if (btnLogoutTop != null)
            {
                btnLogoutTop.Size = new Size(logoutW, 34);
                btnLogoutTop.Location = new Point(rightAnchorForAuth - logoutW - 5, 12);
            }

            if (pnlHeaderUserChip == null || lblHeaderUser == null || avtHeaderUser == null) return;

            string fullDisplay = !string.IsNullOrWhiteSpace(headerUserFullName)
                ? headerUserFullName
                : (lblHeaderUser.Text ?? "").Trim();
            bool hasUser = !string.IsNullOrWhiteSpace(fullDisplay);
            int chipRightAnchor = (btnLogoutTop != null && btnLogoutTop.Visible) ? btnLogoutTop.Left : rightAnchorForAuth;
            int availForChip = chipRightAnchor - minLeft - 5;

            if (hasUser && this.Width >= 480 && availForChip >= 72)
            {
                const int labelLeft = 34;
                const int rightPad = 20;
                const int chipChrome = labelLeft + rightPad;
                int maxChipW = Math.Min(246, availForChip);

                string shortDisplay = GetShortVietnameseName(fullDisplay);
                int fullTextW = TextRenderer.MeasureText(fullDisplay, lblHeaderUser.Font).Width;
                int shortTextW = TextRenderer.MeasureText(shortDisplay, lblHeaderUser.Font).Width;

                bool tightWindow = this.Width <= 610;
                bool fullFits = (fullTextW + chipChrome + 2) <= maxChipW;
                bool useShort = !string.IsNullOrEmpty(shortDisplay) &&
                                shortDisplay != fullDisplay &&
                                (tightWindow || !fullFits);

                string chosenText = useShort ? shortDisplay : fullDisplay;
                int chosenTextW = useShort ? shortTextW : fullTextW;

                if (lblHeaderUser.Text != chosenText)
                {
                    lblHeaderUser.Text = chosenText;
                }

                int chipW = Math.Clamp(chosenTextW + chipChrome + 2, 72, maxChipW);
                pnlHeaderUserChip.Location = new Point(chipRightAnchor - chipW - 5, 12);
                pnlHeaderUserChip.Size = new Size(chipW, 34);
                avtHeaderUser.Location = new Point(4, 4);
                avtHeaderUser.Size = new Size(26, 26);
                lblHeaderUser.Location = new Point(labelLeft, 4);
                lblHeaderUser.Size = new Size(Math.Max(28, chipW - labelLeft - rightPad), 26);
                pnlHeaderUserChip.Visible = true;
            }
            else
            {
                pnlHeaderUserChip.Visible = false;
            }
        }

        private void LayoutBottomNavButtons()
        {
            if (pnlBottomNav == null || btnTabFeed == null) return;
            int totalW = pnlBottomNav.ClientSize.Width;
            int totalH = pnlBottomNav.ClientSize.Height;

            int navW = Math.Clamp(totalW - 32, 240, Math.Min(600, MaxColWidth));
            int startX = Math.Max(16, (totalW - navW) / 2);
            int gap = totalW < 430 ? 6 : 10;
            int tabW = (navW - gap * 2) / 3;
            int btnH = 48;
            int topY = (totalH - btnH) / 2 - 1;

            btnTabFeed.SetBounds(startX, topY, tabW, btnH);
            btnTabCamera.SetBounds(startX + tabW + gap, topY, tabW, btnH);
            btnTabExpense.SetBounds(startX + (tabW + gap) * 2, topY, navW - (tabW + gap) * 2, btnH);

            UpdateSplitHintLabel(totalW, totalH, startX - 6);
            pnlBottomNav.Invalidate();
        }

        private void PaintFloatingBottomNavCapsule(object sender, PaintEventArgs e)
        {
            if (pnlBottomNav == null || pnlBottomNav.IsDisposed || btnTabFeed == null || btnTabExpense == null)
                return;
            if (btnTabFeed.Width <= 0 || btnTabExpense.Width <= 0)
                return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var capRect = new RectangleF(
                btnTabFeed.Left - 6f,
                btnTabFeed.Top - 6f,
                (btnTabExpense.Right - btnTabFeed.Left) + 12f,
                btnTabFeed.Height + 12f);
            float radius = 28f;

            AppPalette p = CurrentTheme ?? LightPalette;
            Color shadowColor = isDarkMode ? Color.Black : Color.FromArgb(15, 23, 42);
            int outerAlpha = isDarkMode ? 24 : 8;
            int innerAlpha = isDarkMode ? 40 : 16;

            using (var shadowPath2 = CreateRoundedPath(capRect.X - 2f, capRect.Y + 3f, capRect.Width + 4f, capRect.Height + 4f, radius + 2f))
            using (var shadowBrush2 = new SolidBrush(Color.FromArgb(outerAlpha, shadowColor)))
                g.FillPath(shadowBrush2, shadowPath2);

            using (var shadowPath1 = CreateRoundedPath(capRect.X - 0.5f, capRect.Y + 2f, capRect.Width + 1f, capRect.Height + 1.5f, radius + 0.5f))
            using (var shadowBrush1 = new SolidBrush(Color.FromArgb(innerAlpha, shadowColor)))
                g.FillPath(shadowBrush1, shadowPath1);

            using (var capPath = CreateRoundedPath(capRect.X, capRect.Y, capRect.Width, capRect.Height, radius))
            using (var capBrush = new SolidBrush(p.FloatingNavBg))
            using (var capPen = new Pen(p.BorderLight, 1f))
            {
                g.FillPath(capBrush, capPath);
                g.DrawPath(capPen, capPath);
            }
        }

        private void UpdateSplitHintLabel(int totalW, int totalH, int navStartX)
        {
            if (lblSplitModeHint == null) return;
            int availLeftW = navStartX - 28;
            if (IsSplitModeCapable && availLeftW >= 210 && activeTabs.Count > 0)
            {
                bool dual = activeTabs.Count >= 2;
                lblSplitModeHint.Text = dual
                    ? "● Đang xem 2 mục • Bấm lại mục đang sáng để tắt bớt"
                    : "● Màn hình rộng: Bấm thêm 1 mục để mở song song";
                lblSplitModeHint.ForeColor = dual ? (isDarkMode ? clrAccentSecondary : clrPrimaryGreen) : clrTextMuted;
                lblSplitModeHint.SetBounds(18, (totalH - 28) / 2, availLeftW, 28);
                lblSplitModeHint.Visible = true;
            }
            else
            {
                lblSplitModeHint.Visible = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84;
            if (m.Msg == WM_NCHITTEST && this.WindowState == FormWindowState.Normal)
            {
                int lp = m.LParam.ToInt32();
                Point screenPt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                int hit = GetResizeHitTest(screenPt);
                if (hit != 0)
                {
                    m.Result = (IntPtr)hit;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (IsTabActive("CAMERA") && keyData == (Keys.Control | Keys.V))
            {
                if (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList())
                {
                    if (pasteImageToCameraAction != null)
                    {
                        pasteImageToCameraAction.Invoke();
                        return true;
                    }
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateBottomTabIcons()
        {
            AppPalette p = CurrentTheme ?? LightPalette;
            int unpaidCount = GetUnpaidSplitCount();
            var tabs = new (string Key, GradientPillButton Btn, UiIcon Icon)[]
            {
                ("FEED", btnTabFeed, UiIcon.Feed),
                ("CAMERA", btnTabCamera, UiIcon.Camera),
                ("EXPENSE", btnTabExpense, UiIcon.Wallet)
            };

            foreach (var t in tabs)
            {
                if (t.Btn == null || t.Btn.IsDisposed) continue;
                bool active = activeTabs.Contains(t.Key);
                t.Btn.IsGradientActive = active;
                t.Btn.GradientStart = p.AccentPrimary;
                t.Btn.GradientEnd = p.AccentSecondary;
                t.Btn.FillColor = active ? clrPrimaryGreen : Color.Transparent;
                t.Btn.ForeColor = active ? Color.White : clrIndigo;
                t.Btn.HoverState.FillColor = active ? clrPrimaryGreen : clrInputBg;
                t.Btn.DisabledState.FillColor = p.FloatingNavBg;
                t.Btn.DisabledState.ForeColor = clrTextMuted;
                t.Btn.DisabledState.BorderColor = clrBorderLight;
                t.Btn.BorderThickness = 0;
                t.Btn.BorderRadius = 22;
                AttachBtnIcon(t.Btn, t.Icon, active ? Color.White : clrIndigo, 16);
            }

            if (btnTabExpense != null && !btnTabExpense.IsDisposed)
            {
                btnTabExpense.BadgeCount = unpaidCount;
                btnTabExpense.BadgeFillColor = p.Danger;
                btnTabExpense.BadgeHaloColor = btnTabExpense.IsGradientActive
                    ? BlendControlColor(p.AccentPrimary, p.AccentSecondary, 0.55f)
                    : p.FloatingNavBg;
                btnTabExpense.Invalidate();
            }

            pnlBottomNav?.Invalidate();

            if (pnlBottomNav != null && btnTabFeed != null)
            {
                UpdateSplitHintLabel(pnlBottomNav.ClientSize.Width, pnlBottomNav.ClientSize.Height, btnTabFeed.Left - 6);
            }
        }

        private Control CreateContentForTab(string tabKey)
        {
            return tabKey switch
            {
                "FEED" => isFeedShowingGallery ? BuildMyGalleryControl() : BuildFeedScreen(),
                "CAMERA" => BuildCameraScreen(),
                "EXPENSE" => BuildExpenseScreen(),
                _ => BuildFeedScreen()
            };
        }

        private Panel GetOrCreatePaneHost(string tabKey)
        {
            if (paneHosts.TryGetValue(tabKey, out Panel existing) && existing != null && !existing.IsDisposed)
            {
                return existing;
            }

            var host = new SmoothScrollPanel
            {
                Dock = DockStyle.Fill,
                BackColor = clrAppBg,
                Margin = Padding.Empty
            };
            AttachEdgeResizeRedirector(host);

            Control content = CreateContentForTab(tabKey);
            content.Dock = DockStyle.Fill;
            host.Controls.Add(content);

            paneHosts[tabKey] = host;
            return host;
        }

        private void DisposeRemovedPaneHosts()
        {
            var staleKeys = paneHosts.Keys.Where(k => !activeTabs.Contains(k)).ToList();
            foreach (string key in staleKeys)
            {
                if (key == "CAMERA")
                {
                    StopWebcam();
                    cameraDraftCapture = null;
                    cameraDraftRestore = null;
                }
                if (paneHosts.TryGetValue(key, out Panel host))
                {
                    paneHosts.Remove(key);
                    try
                    {
                        host.Parent?.Controls.Remove(host);
                        host.Dispose();
                    }
                    catch { }
                }
            }
        }

        protected void ClearAllTabPanes()
        {
            CloseChatWindow();
            StopWebcam();
            onAuthFailedUI = null;
            authDraftCapture = null;
            authDraftRestore = null;
            cameraDraftCapture = null;
            cameraDraftRestore = null;
            activeTabs.Clear();
            isFeedShowingGallery = false;
            foreach (var host in paneHosts.Values.ToList())
            {
                try
                {
                    host.Parent?.Controls.Remove(host);
                    host.Dispose();
                }
                catch { }
            }
            paneHosts.Clear();
            UpdateBottomTabIcons();
        }

        protected void RenderActiveTabLayout()
        {
            if (activeTabs.Count == 0) return;
            activeTabName = activeTabs[activeTabs.Count - 1];

            RunWithoutRedraw(pnlMainContainer, () =>
            {
                // Tháo các paneHost đang giữ ra khỏi container cũ trước khi Dispose container cũ
                foreach (var keptHost in paneHosts.Values)
                {
                    try { keptHost.Parent?.Controls.Remove(keptHost); } catch { }
                }

                DisposeRemovedPaneHosts();

                var oldRootControls = pnlMainContainer.Controls.Cast<Control>().ToList();
                pnlMainContainer.Controls.Clear();
                foreach (var oldCtrl in oldRootControls)
                {
                    if (!paneHosts.Values.Contains(oldCtrl))
                    {
                        try { oldCtrl.Dispose(); } catch { }
                    }
                }

                if (activeTabs.Count == 1)
                {
                    Panel singleHost = GetOrCreatePaneHost(activeTabs[0]);
                    singleHost.Dock = DockStyle.Fill;
                    pnlMainContainer.Controls.Add(singleHost);
                }
                else
                {
                    var splitGrid = new BufferedTableLayout
                    {
                        Dock = DockStyle.Fill,
                        ColumnCount = 3,
                        RowCount = 1,
                        BackColor = clrAppBg,
                        Margin = Padding.Empty,
                        Padding = Padding.Empty
                    };
                    splitGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
                    splitGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1F));
                    splitGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
                    splitGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                    AttachEdgeResizeRedirector(splitGrid);

                    Panel leftHost = GetOrCreatePaneHost(activeTabs[0]);
                    leftHost.Dock = DockStyle.Fill;

                    Panel divider = new Panel
                    {
                        Dock = DockStyle.Fill,
                        Margin = Padding.Empty,
                        BackColor = clrBorderLight
                    };

                    Panel rightHost = GetOrCreatePaneHost(activeTabs[1]);
                    rightHost.Dock = DockStyle.Fill;

                    splitGrid.Controls.Add(leftHost, 0, 0);
                    splitGrid.Controls.Add(divider, 1, 0);
                    splitGrid.Controls.Add(rightHost, 2, 0);

                    pnlMainContainer.Controls.Add(splitGrid);
                }

                UpdateBottomTabIcons();
            });
        }

        protected void RefreshPaneContent(string tabKey)
        {
            if (!paneHosts.TryGetValue(tabKey, out Panel host) || host == null || host.IsDisposed)
                return;

            int savedScrollY = 0;
            bool restoreScroll = (tabKey == "FEED" || tabKey == "EXPENSE");
            if (restoreScroll && host.Controls.Count > 0 && host.Controls[0] is AndroidOverlayScrollPanel prevScroll && !prevScroll.IsDisposed)
            {
                savedScrollY = prevScroll.ScrollOffsetY;
            }

            if (tabKey == "CAMERA")
            {
                StopWebcam();
                cameraDraftCapture = null;
                cameraDraftRestore = null;
            }

            RunWithoutRedraw(host, () =>
            {
                var oldChildren = host.Controls.Cast<Control>().ToList();
                host.Controls.Clear();
                foreach (var oc in oldChildren)
                {
                    try { oc.Dispose(); } catch { }
                }

                Control fresh = CreateContentForTab(tabKey);
                fresh.Dock = DockStyle.Fill;
                host.Controls.Add(fresh);
                if (restoreScroll && savedScrollY > 0 && fresh is AndroidOverlayScrollPanel freshScroll && !freshScroll.IsDisposed)
                {
                    freshScroll.SyncLayout();
                    freshScroll.SetScrollOffset(savedScrollY, animate: false);
                }
            });
        }

        protected void RefreshDataDrivenPanesOnSync()
        {
            if (IsTabActive("FEED"))
                RefreshPaneContent("FEED");
            if (IsTabActive("EXPENSE"))
                RefreshPaneContent("EXPENSE");
            if (IsTabActive("CAMERA"))
                refreshCameraFriendsAction?.Invoke();
        }

        protected void OpenInitialAuthenticatedTab(string tabKey = "FEED")
        {
            ClearAllTabPanes();
            activeTabs.Add(tabKey);
            activeTabName = tabKey;
            RenderActiveTabLayout();
        }

        protected void HandleBottomTabClick(string clickedTab)
        {
            CloseChatWindow();
            if (!IsSplitModeCapable)
            {
                if (activeTabs.Count == 1 && activeTabs[0] == clickedTab)
                {
                    if (clickedTab == "FEED" && isFeedShowingGallery)
                    {
                        isFeedShowingGallery = false;
                        RefreshPaneContent("FEED");
                    }
                    return;
                }

                activeTabs.Clear();
                activeTabs.Add(clickedTab);
                if (clickedTab == "FEED") isFeedShowingGallery = false;
                RenderActiveTabLayout();
                return;
            }

            // Chế độ Full Screen / Màn hình rộng: hỗ trợ bật song song 2 mục và bấm lại để tắt bớt
            if (activeTabs.Contains(clickedTab))
            {
                if (activeTabs.Count >= 2)
                {
                    activeTabs.Remove(clickedTab);
                    RenderActiveTabLayout();
                }
                else if (clickedTab == "FEED" && isFeedShowingGallery)
                {
                    isFeedShowingGallery = false;
                    RefreshPaneContent("FEED");
                }
                return;
            }

            if (activeTabs.Count >= 2)
            {
                activeTabs.RemoveAt(0);
            }
            if (clickedTab == "FEED") isFeedShowingGallery = false;
            activeTabs.Add(clickedTab);
            RenderActiveTabLayout();
        }

        protected void EnsureTabVisible(string tabKey)
        {
            if (activeTabs.Contains(tabKey))
            {
                activeTabName = tabKey;
                if (tabKey == "FEED" && isFeedShowingGallery)
                {
                    isFeedShowingGallery = false;
                    RefreshPaneContent("FEED");
                }
                UpdateBottomTabIcons();
                return;
            }
            HandleBottomTabClick(tabKey);
        }

        private void CollapseToSingleMostRecentTab()
        {
            if (activeTabs.Count <= 1) return;
            string keep = activeTabs[activeTabs.Count - 1];
            activeTabs.Clear();
            activeTabs.Add(keep);
            RenderActiveTabLayout();
        }

        protected void SetMainScreen(Control screenContent)
        {
            screenContent.Dock = DockStyle.Fill;
            RunWithoutRedraw(pnlMainContainer, () =>
            {
                var oldControls = pnlMainContainer.Controls.Cast<Control>().ToList();
                pnlMainContainer.Controls.Clear();
                foreach (var oldCtrl in oldControls)
                {
                    try { oldCtrl.Dispose(); } catch { }
                }
                pnlMainContainer.Controls.Add(screenContent);
            });
        }
    }
}