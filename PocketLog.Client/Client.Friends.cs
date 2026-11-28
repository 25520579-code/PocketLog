using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Guna.UI2.WinForms;
using PocketLog.Shared;

namespace PocketLog.Client
{
    public partial class Client
    {
        private sealed class DrawerBackdropPanel : Panel
        {
            public DrawerBackdropPanel()
            {
                DoubleBuffered = true;
                SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.ResizeRedraw,
                    true);
            }
        }

        private string currentFriendsSearchKeyword = "";
        private int lastRenderedDrawerW = 0;

        private int ComputeDrawerWidth(int backdropWidth)
        {
            int maxAllowed = Math.Max(260, backdropWidth - 20);
            int target = (int)(backdropWidth * 0.90f);
            return Math.Clamp(target, Math.Min(360, maxAllowed), Math.Min(520, maxAllowed));
        }

        private void SetupFriendsDrawer()
        {
            pnlDrawerBackdrop = new DrawerBackdropPanel
            {
                Location = new Point(1, 56),
                Size = new Size(this.ClientSize.Width - 2, this.ClientSize.Height - 124),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = CurrentTheme.DrawerBackdrop,
                Visible = false
            };
            pnlDrawerBackdrop.Click += (s, e) => CloseFriendsDrawer();
            pnlDrawerBackdrop.Paint += (s, e) =>
            {
                if (pnlFriendsDrawer == null || pnlFriendsDrawer.IsDisposed || !pnlFriendsDrawer.Visible)
                    return;

                int edgeX = pnlFriendsDrawer.Left;
                int h = pnlDrawerBackdrop.Height;
                if (h <= 0 || edgeX <= 0 || edgeX > pnlDrawerBackdrop.Width + 14)
                    return;

                Color shadowBase = isDarkMode ? Color.Black : Color.FromArgb(15, 23, 42);
                ReadOnlySpan<(int Offset, int Width, int Alpha)> steps = isDarkMode
                    ? stackalloc (int, int, int)[]
                    {
                        (14, 4, 36),
                        (10, 4, 72),
                        (6, 3, 118),
                        (3, 3, 168)
                    }
                    : stackalloc (int, int, int)[]
                    {
                        (14, 4, 12),
                        (10, 4, 24),
                        (6, 3, 40),
                        (3, 3, 62)
                    };

                foreach (var step in steps)
                {
                    int x = edgeX - step.Offset;
                    int sw = step.Width;
                    if (x + sw <= 0 || x >= pnlDrawerBackdrop.Width) continue;
                    using var brush = new SolidBrush(Color.FromArgb(step.Alpha, shadowBase));
                    e.Graphics.FillRectangle(brush, x, 0, sw, h);
                }
            };

            pnlFriendsDrawer = new Guna2Panel
            {
                Location = new Point(pnlDrawerBackdrop.Width, 0),
                Size = new Size(360, pnlDrawerBackdrop.Height),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right,
                FillColor = clrCardBg,
                BorderColor = clrBorderLight,
                BorderThickness = 1,
                UseTransparentBackground = true
            };
            pnlDrawerBackdrop.Controls.Add(pnlFriendsDrawer);
            this.Controls.Add(pnlDrawerBackdrop);

            pnlDrawerBackdrop.Resize += (s, e) =>
            {
                int drawerW = ComputeDrawerWidth(pnlDrawerBackdrop.Width);
                pnlFriendsDrawer.Width = drawerW;
                pnlFriendsDrawer.Height = pnlDrawerBackdrop.Height;
                if (pnlDrawerBackdrop.Visible)
                {
                    drawerTargetX = pnlDrawerBackdrop.Width - drawerW;
                    pnlFriendsDrawer.Left = drawerTargetX;
                    bool prevStacked = Math.Max(220, lastRenderedDrawerW - 40) < 410;
                    bool nextStacked = Math.Max(220, drawerW - 40) < 410;
                    if (prevStacked != nextStacked || Math.Abs(drawerW - lastRenderedDrawerW) >= 48)
                    {
                        RenderFriendsDrawerContent(currentFriendsSearchKeyword);
                    }
                    else
                    {
                        foreach (Control c in pnlFriendsDrawer.Controls)
                        {
                            if (c is AndroidOverlayScrollPanel sc && !sc.IsDisposed) sc.SyncLayout();
                        }
                    }
                    pnlDrawerBackdrop.Invalidate();
                }
            };

            drawerTimer = new System.Windows.Forms.Timer { Interval = 16 };
            drawerTimer.Tick += (s, e) =>
            {
                if (IsDisposed || drawerTimer == null || pnlDrawerBackdrop == null || pnlDrawerBackdrop.IsDisposed || pnlFriendsDrawer == null || pnlFriendsDrawer.IsDisposed)
                {
                    drawerTimer?.Stop();
                    return;
                }
                int cur = pnlFriendsDrawer.Left;
                void InvalidateSlidingStrip(int oldLeft, int newLeft)
                {
                    int minX = Math.Max(0, Math.Min(oldLeft, newLeft) - 18);
                    int maxX = Math.Min(pnlDrawerBackdrop.Width, Math.Max(oldLeft, newLeft) + 4);
                    if (maxX > minX)
                        pnlDrawerBackdrop.Invalidate(new Rectangle(minX, 0, maxX - minX, pnlDrawerBackdrop.Height));
                }

                if (cur > drawerTargetX)
                {
                    int next = Math.Max(drawerTargetX, cur - Math.Max(28, (cur - drawerTargetX) / 2));
                    pnlFriendsDrawer.Left = next;
                    InvalidateSlidingStrip(cur, next);
                }
                else if (cur < drawerTargetX)
                {
                    int next = Math.Min(drawerTargetX, cur + Math.Max(28, (drawerTargetX - cur) / 2));
                    pnlFriendsDrawer.Left = next;
                    InvalidateSlidingStrip(cur, next);
                    if (next >= pnlDrawerBackdrop.Width)
                    {
                        pnlDrawerBackdrop.Visible = false;
                        drawerTimer.Stop();
                    }
                }
                else
                {
                    drawerTimer.Stop();
                    InvalidateSlidingStrip(cur, cur);
                }
            };

            EventHandler disposeDrawerTimer = null;
            disposeDrawerTimer = (s, e) =>
            {
                this.Disposed -= disposeDrawerTimer;
                if (drawerTimer != null)
                {
                    try { drawerTimer.Stop(); } catch { }
                    try { drawerTimer.Dispose(); } catch { }
                    drawerTimer = null;
                }
            };
            this.Disposed += disposeDrawerTimer;
        }

        private void OpenFriendsDrawer()
        {
            if (IsDisposed || drawerTimer == null) return;
            friendDrawerFeedback = "";
            currentFriendsSearchKeyword = "";
            if (currentUserId > 0)
            {
                _ = SendPacketSafeAsync(TcpPacket.Create(PacketType.SYNC_REQ, currentUserId));
            }

            pnlDrawerBackdrop.BackColor = CurrentTheme.DrawerBackdrop;
            pnlDrawerBackdrop.Bounds = pnlMainContainer.Bounds;
            int drawerW = ComputeDrawerWidth(pnlDrawerBackdrop.Width);
            pnlFriendsDrawer.FillColor = clrCardBg;
            pnlFriendsDrawer.BorderColor = clrBorderLight;
            pnlFriendsDrawer.Size = new Size(drawerW, pnlDrawerBackdrop.Height);

            RenderFriendsDrawerContent("");
            pnlDrawerBackdrop.Visible = true;
            pnlDrawerBackdrop.BringToFront();
            pnlFriendsDrawer.Left = pnlDrawerBackdrop.Width;
            drawerTargetX = pnlDrawerBackdrop.Width - drawerW;
            pnlDrawerBackdrop.Invalidate();
            drawerTimer.Start();
        }

        private void CloseFriendsDrawer()
        {
            if (IsDisposed || drawerTimer == null) return;
            drawerTargetX = pnlDrawerBackdrop.Width;
            drawerTimer.Start();
        }

        private void RenderFriendsDrawerContent(string keyword)
        {
            currentFriendsSearchKeyword = keyword ?? "";
            var oldCtrls = pnlFriendsDrawer.Controls.Cast<Control>().ToList();
            pnlFriendsDrawer.Controls.Clear();
            foreach (var oc in oldCtrls) { try { oc.Dispose(); } catch { } }
            int dw = pnlFriendsDrawer.Width;
            lastRenderedDrawerW = dw;

            pnlFriendsDrawer.FillColor = clrCardBg;
            pnlFriendsDrawer.BorderColor = clrBorderLight;
            Color accentText = isDarkMode ? clrAccentSecondary : clrPrimaryGreen;
            pnlFriendsDrawer.Controls.Add(MakeSoftIconBadge(UiIcon.Users, 16, 14, 34, 11, clrSoftGreenBg, accentText));

            var btnClose = MakeBtn("", dw - 48, 13, 34, 34, 12, clrInputBg, clrTextMain, clrBorderLight, 1);
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Image = CreateVectorIcon(UiIcon.Close, clrIndigo, 15);
            btnClose.ImageSize = new Size(15, 15);
            btnClose.HoverState.FillColor = clrSoftRedBg;
            btnClose.HoverState.BorderColor = clrRedDanger;
            AttachControlImageDisposal(btnClose);
            btnClose.Click += (s, e) => CloseFriendsDrawer();
            pnlFriendsDrawer.Controls.Add(btnClose);

            // Header title với badge lời mời
            string headText = incomingFriendRequests.Count > 0
                ? $"Bạn bè • {incomingFriendRequests.Count} lời mời"
                : "Bạn bè của bạn";
            var lblHead = MakeLabel(headText, 58, 18, 11F, FontStyle.Bold,
                incomingFriendRequests.Count > 0 ? clrRedDanger : clrTextMain,
                Math.Max(100, btnClose.Left - 66));
            SetControlFont(lblHead, FontBold(11F));
            lblHead.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlFriendsDrawer.Controls.Add(lblHead);

            int addBtnW = Math.Max(118, MeasurePillBtnWidth("+ Kết bạn", 8.8F, 14));
            int searchW = Math.Max(100, dw - 16 - addBtnW - 8 - 16);
            var txtSearch = MakeTextBox(keyword, "Tìm bạn hoặc username...", 16, 58, searchW, 42, clrCardBg);
            txtSearch.BorderRadius = 14;
            txtSearch.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            var btnAddNew = MakeBtn("+ Kết bạn", 16 + searchW + 8, 58, addBtnW, 42, 14, clrPrimaryGreen, Color.White, clrPrimaryGreen, 0, 8.8F);
            btnAddNew.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            int listTopY = 108;
            if (!string.IsNullOrEmpty(friendDrawerFeedback))
            {
                Label lblFeedback = MakeLabel(
                    friendDrawerFeedback,
                    16, 104, 8.4F, FontStyle.Bold,
                    friendDrawerFeedbackSuccess ? CurrentTheme.Success : clrRedDanger,
                    dw - 32);
                lblFeedback.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                pnlFriendsDrawer.Controls.Add(lblFeedback);
                listTopY = 134;
            }

            var listScroll = new AndroidOverlayScrollPanel(this)
            {
                Location = new Point(12, listTopY),
                Size = new Size(dw - 20, pnlFriendsDrawer.Height - listTopY - 12),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                CenterColumnMode = false,
                BackColor = clrCardBg
            };
            listScroll.SyncLayout();

            Action<string> refreshList = (kw) =>
            {
                currentFriendsSearchKeyword = kw ?? "";
                listScroll.SyncLayout();
                int rowW = Math.Max(220, listScroll.ContentHost.Width);
                int labelW = Math.Max(180, rowW - 8);
                listScroll.ContentHost.SuspendLayout();
                try
                {
                    var prevRows = listScroll.ContentHost.Controls.Cast<Control>().ToList();
                    listScroll.ContentHost.Controls.Clear();
                    foreach (var pr in prevRows) { try { pr.Dispose(); } catch { } }
                    string q = (kw ?? "").Trim().ToLower();
                    int y = 4;

                    // ── SECTION: Lời mời kết bạn đến ──────────────────────────
                    var filteredRequests = incomingFriendRequests
                        .Where(r => string.IsNullOrEmpty(q) || r.FullName.ToLower().Contains(q) || r.Username.ToLower().Contains(q))
                        .ToList();

                    if (filteredRequests.Count > 0)
                    {
                        listScroll.ContentHost.Controls.Add(MakeLabel(
                            $"Lời mời kết bạn ({filteredRequests.Count})",
                            4, y, 8.8F, FontStyle.Bold, accentText, labelW));
                        y += 28;

                        foreach (var req in filteredRequests)
                        {
                            var card = BuildFriendRequestCard(req, rowW);
                            card.Location = new Point(0, y);
                            listScroll.ContentHost.Controls.Add(card);
                            y += card.Height + 8;
                        }
                        y += 8;
                    }

                    // ── SECTION: Bạn bè đã kết nối ────────────────────────────
                    var filteredFriends = myFriends
                        .Where(f => string.IsNullOrEmpty(q) || f.Name.ToLower().Contains(q) || f.Handle.ToLower().Contains(q))
                        .ToList();

                    listScroll.ContentHost.Controls.Add(MakeLabel($"Đã kết nối ({filteredFriends.Count})", 4, y, 8.8F, FontStyle.Bold, accentText, labelW));
                    y += 28;

                    if (filteredFriends.Count == 0)
                    {
                        listScroll.ContentHost.Controls.Add(MakeLabel("Chưa có bạn bè phù hợp. Bạn có thể chọn nhanh bên dưới.", 4, y, 8.2F, FontStyle.Regular, clrTextMuted, labelW, lines: 2));
                        y += 44;
                    }
                    else
                    {
                        foreach (var fUser in filteredFriends)
                        {
                            var card = BuildFriendItemRow(fUser, rowW, true);
                            card.Location = new Point(0, y);
                            listScroll.ContentHost.Controls.Add(card);
                            y += card.Height + 6;
                        }
                    }

                    y += 10;

                    // ── SECTION: Gợi ý kết bạn ───────────────────────────────
                    var filteredSuggestions = friendSuggestions
                        .Where(s => !string.Equals(s.FriendStatus, "IncomingPending", StringComparison.OrdinalIgnoreCase))
                        .Where(s => string.IsNullOrEmpty(q) || s.Name.ToLower().Contains(q) || s.Handle.ToLower().Contains(q))
                        .ToList();

                    listScroll.ContentHost.Controls.Add(MakeLabel($"Gợi ý kết bạn trên hệ thống ({filteredSuggestions.Count})", 4, y, 8.8F, FontStyle.Bold, clrIndigo, labelW));
                    y += 28;

                    if (filteredSuggestions.Count == 0)
                    {
                        listScroll.ContentHost.Controls.Add(MakeLabel("Không còn người dùng mới nào để gợi ý.", 4, y, 8.2F, FontStyle.Regular, clrTextMuted, labelW));
                        y += 34;
                    }
                    else
                    {
                        foreach (var sUser in filteredSuggestions)
                        {
                            var card = BuildFriendItemRow(sUser, rowW, false);
                            card.Location = new Point(0, y);
                            listScroll.ContentHost.Controls.Add(card);
                            y += 82;
                        }
                    }

                    listScroll.ContentHost.Height = y + 20;
                }
                finally
                {
                    listScroll.ContentHost.ResumeLayout(false);
                }
                listScroll.SyncLayout();
                listScroll.SetScrollOffset(0, animate: false);
            };

            txtSearch.TextChanged += (s, e) => refreshList(txtSearch.Text);
            btnAddNew.Click += async (s, e) =>
            {
                string raw = txtSearch.Text.Trim();
                if (string.IsNullOrEmpty(raw)) return;
                await SendPacketSafeAsync(TcpPacket.Create(PacketType.ADD_FRIEND_REQ, new AddFriendRequestDto
                {
                    RequesterId = currentUserId,
                    TargetKeyword = raw
                }));
                if (!txtSearch.IsDisposed) txtSearch.Text = "";
            };

            refreshList(keyword);
            pnlFriendsDrawer.Controls.AddRange(new Control[] { txtSearch, btnAddNew, listScroll });
            btnClose.BringToFront();
            btnAddNew.BringToFront();
            pnlDrawerBackdrop?.Invalidate();
        }

        /// <summary>Card hiển thị một lời mời kết bạn đến với nút Chấp nhận / Từ chối.</summary>
        private ElevatedCardPanel BuildFriendRequestCard(FriendRequestDto req, int rowWidth)
        {
            AppPalette theme = CurrentTheme;
            var row = new ElevatedCardPanel(this)
            {
                Size = new Size(rowWidth, 102),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                CornerRadius = 18,
                ElevationLevel = 1,
                CardFillColor = clrSoftGreenBg,
                CardBorderColor = clrSoftGreenBorder,
                CardBorderThickness = 1,
                BackColor = clrCardBg
            };

            Rectangle inner = row.InnerCardBounds;
            string initial = GetAvatarInitial(req.FullName);

            var avtHost = new Panel
            {
                Size = new Size(42, 42),
                Location = new Point(inner.X + 8, inner.Y + 8),
                BackColor = Color.Transparent
            };
            avtHost.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var innerRect = new RectangleF(3f, 3f, 36f, 36f);
                using (var br = new SolidBrush(theme.AccentPrimary))
                    g.FillEllipse(br, innerRect);
                Font f2 = GetCachedPaintFont(10F, FontStyle.Bold);
                TextRenderer.DrawText(g, initial, f2, Rectangle.Round(innerRect), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (req.IsOnline)
                {
                    using var haloBr = new SolidBrush(clrSoftGreenBg);
                    using var dotBr = new SolidBrush(theme.Success);
                    g.FillEllipse(haloBr, 28f, 28f, 12f, 12f);
                    g.FillEllipse(dotBr, 30f, 30f, 8f, 8f);
                }
            };

            int textMaxW = Math.Max(100, inner.Width - 62);
            string handleText = req.Username.StartsWith("@") ? req.Username : $"@{req.Username}";
            string subText = string.IsNullOrWhiteSpace(req.CreatedAt) ? handleText : $"{handleText} • {req.CreatedAt}";
            var lblName = MakeLabel(req.FullName, inner.X + 56, inner.Y + 6, 9.5F, FontStyle.Bold, clrTextMain, textMaxW);
            lblName.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var lblSub = MakeLabel(subText, inner.X + 56, inner.Y + 28, 8.1F, FontStyle.Regular, clrTextMuted, textMaxW);
            lblSub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            int acceptW = Math.Max(106, MeasurePillBtnWidth("Chấp nhận", 8.2F, 14, true, 13));
            int rejectW = Math.Max(92, MeasurePillBtnWidth("Từ chối", 8.2F, 14, true, 13));
            int btnY = inner.Y + 54;

            var btnAccept = MakeBtn("Chấp nhận", inner.Right - acceptW - 8, btnY, acceptW, 32, 13,
                clrPrimaryGreen, Color.White, clrPrimaryGreen, 0, 8.2F);
            btnAccept.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            AttachBtnIcon(btnAccept, UiIcon.Check, Color.White, 13);
            AttachControlImageDisposal(btnAccept);

            var btnReject = MakeBtn("Từ chối", btnAccept.Left - rejectW - 8, btnY, rejectW, 32, 13,
                clrCardBg, clrRedDanger, clrRedDanger, 1, 8.2F);
            btnReject.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReject.HoverState.FillColor = clrSoftRedBg;
            AttachBtnIcon(btnReject, UiIcon.Close, clrRedDanger, 13);
            AttachControlImageDisposal(btnReject);

            btnAccept.Click += async (s, e) =>
            {
                btnAccept.Enabled = false;
                btnReject.Enabled = false;
                await SendPacketSafeAsync(TcpPacket.Create(PacketType.RESPOND_FRIEND_REQ, new RespondFriendRequestDto
                {
                    RequesterId = req.RequesterId,
                    AddresseeId = currentUserId,
                    Accept = true
                }));
                friendDrawerFeedback = $"Đã chấp nhận kết bạn với {req.FullName}!";
                friendDrawerFeedbackSuccess = true;
            };

            btnReject.Click += async (s, e) =>
            {
                btnAccept.Enabled = false;
                btnReject.Enabled = false;
                await SendPacketSafeAsync(TcpPacket.Create(PacketType.RESPOND_FRIEND_REQ, new RespondFriendRequestDto
                {
                    RequesterId = req.RequesterId,
                    AddresseeId = currentUserId,
                    Accept = false
                }));
                friendDrawerFeedback = $"Đã từ chối lời mời từ {req.FullName}.";
                friendDrawerFeedbackSuccess = false;
            };

            row.Controls.Add(avtHost);
            row.Controls.Add(lblName);
            row.Controls.Add(lblSub);
            row.Controls.Add(btnReject);
            row.Controls.Add(btnAccept);
            return row;
        }

        private ElevatedCardPanel BuildFriendItemRow(FriendUser u, int rowWidth, bool isAlreadyFriend)
        {
            AppPalette theme = CurrentTheme;
            bool stackActionsBelow = isAlreadyFriend && rowWidth < 410;
            int rowHeight = stackActionsBelow ? 102 : 78;
            var row = new ElevatedCardPanel(this)
            {
                Size = new Size(rowWidth, rowHeight),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                CornerRadius = 18,
                ElevationLevel = 1,
                CardFillColor = clrInputBg,
                CardBorderColor = isAlreadyFriend ? clrSoftGreenBorder : clrBorderLight,
                CardBorderThickness = 1,
                BackColor = clrCardBg
            };

            Rectangle inner = row.InnerCardBounds;
            string initial = GetAvatarInitial(u.Name);
            var avtHost = new Panel
            {
                Size = new Size(46, 46),
                Location = new Point(inner.X + 8, stackActionsBelow ? inner.Y + 8 : inner.Y + 12),
                BackColor = Color.Transparent
            };
            avtHost.Paint += (s, e) =>
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                var ringRect = new RectangleF(2f, 2f, 40f, 40f);
                if (isAlreadyFriend)
                {
                    if (u.IsOnline)
                    {
                        using var ringBrush = new LinearGradientBrush(ringRect, theme.AccentPrimary, theme.AccentSecondary, 45f);
                        using var ringPen = new Pen(ringBrush, 2.2f);
                        g.DrawEllipse(ringPen, ringRect);
                    }
                    else
                    {
                        using var ringPen = new Pen(theme.SoftAccentBorder, 1.8f);
                        g.DrawEllipse(ringPen, ringRect);
                    }
                }
                else
                {
                    using var ringPen = new Pen(theme.BorderLight, 1.4f);
                    g.DrawEllipse(ringPen, ringRect);
                }

                var innerRect = new RectangleF(5.5f, 5.5f, 33f, 33f);
                Color avatarFill = isAlreadyFriend ? theme.AccentPrimary : Color.FromArgb(100, 116, 139);
                using (var avtBrush = new SolidBrush(avatarFill))
                {
                    g.FillEllipse(avtBrush, innerRect);
                }

                Font initFont = GetCachedPaintFont(10F, FontStyle.Bold);
                TextRenderer.DrawText(
                    g,
                    initial,
                    initFont,
                    Rectangle.Round(innerRect),
                    Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                if (u.IsOnline)
                {
                    using var haloBrush = new SolidBrush(theme.InputBg);
                    using var dotBrush = new SolidBrush(theme.Success);
                    g.FillEllipse(haloBrush, 30f, 30f, 13f, 13f);
                    g.FillEllipse(dotBrush, 32f, 32f, 9f, 9f);
                }
            };

            int peerUnread = isAlreadyFriend ? GetUnreadCountFromPeer(u.UserId) : 0;
            string chatLabel = peerUnread > 0 ? $"Chat ({peerUnread})" : "Chat";
            int actionBtnW = Math.Max(84, Math.Max(
                MeasurePillBtnWidth("+ Kết bạn", 8.0F, 12),
                MeasurePillBtnWidth("Chắc xóa?", 8.0F, 12)));
            int chatBtnW = isAlreadyFriend ? Math.Max(68, MeasurePillBtnWidth(chatLabel, 8.0F, 10, true, 13)) : 0;
            int reservedRightW = (!stackActionsBelow && isAlreadyFriend)
                ? (actionBtnW + 6 + chatBtnW + 8)
                : (!stackActionsBelow ? actionBtnW + 8 : 0);
            int textMaxW = Math.Max(60, inner.Width - 58 - reservedRightW - 8);

            string stateLabel = u.IsOnline ? "Đang hoạt động" : "Ngoại tuyến";
            Color stateColor = u.IsOnline ? theme.Success : clrTextMuted;

            var lblName = MakeLabel(u.Name, inner.X + 58, stackActionsBelow ? inner.Y + 6 : inner.Y + 11, 9.6F, FontStyle.Bold, clrTextMain, textMaxW);
            lblName.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            var lblSub = MakeLabel($"{u.Handle} • {stateLabel}", inner.X + 58, stackActionsBelow ? inner.Y + 29 : inner.Y + 39, 8.2F, FontStyle.Regular, stateColor, textMaxW);
            lblSub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            row.Controls.Add(avtHost);
            row.Controls.Add(lblName);
            row.Controls.Add(lblSub);

            int btnY = stackActionsBelow ? inner.Y + 54 : inner.Y + 17;
            int btnH = stackActionsBelow ? 32 : 36;

            if (isAlreadyFriend)
            {
                bool confirmRemove = false;

                Action openPeerChat = () =>
                {
                    CloseFriendsDrawer();
                    OpenChatWindow(u.UserId, u.Name);
                };

                avtHost.Cursor = Cursors.Hand;
                lblName.Cursor = Cursors.Hand;
                lblSub.Cursor = Cursors.Hand;
                avtHost.Click += (s, e) => openPeerChat();
                lblName.Click += (s, e) => openPeerChat();
                lblSub.Click += (s, e) => openPeerChat();

                Color chatFill = peerUnread > 0 ? clrPrimaryGreen : clrSoftGreenBg;
                Color chatFore = peerUnread > 0 ? Color.White : (isDarkMode ? clrAccentSecondary : clrPrimaryGreen);
                Color chatBorder = peerUnread > 0 ? clrPrimaryGreen : clrSoftGreenBorder;

                var btnChat = MakeBtn(chatLabel, inner.Right - actionBtnW - 8 - chatBtnW - 6, btnY, chatBtnW, btnH, 13,
                    chatFill, chatFore, chatBorder, peerUnread > 0 ? 0 : 1, 8.0F);
                btnChat.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btnChat.HoverState.FillColor = clrPrimaryGreen;
                btnChat.HoverState.ForeColor = Color.White;
                AttachBtnIcon(btnChat, UiIcon.Chat, chatFore, 13);
                AttachControlImageDisposal(btnChat);
                btnChat.Click += (s, e) => openPeerChat();
                row.Controls.Add(btnChat);

                var btnRemove = MakeBtn("Xóa bạn", inner.Right - actionBtnW - 8, btnY, actionBtnW, btnH, 13, clrCardBg, clrIndigo, clrBorderLight, 1, 8.0F);
                btnRemove.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btnRemove.HoverState.FillColor = clrSoftRedBg;
                btnRemove.HoverState.ForeColor = clrRedDanger;
                btnRemove.HoverState.BorderColor = clrRedDanger;
                btnRemove.Click += async (s, e) =>
                {
                    if (!confirmRemove)
                    {
                        confirmRemove = true;
                        btnRemove.Text = "Chắc xóa?";
                        btnRemove.FillColor = clrSoftRedBg;
                        btnRemove.ForeColor = clrRedDanger;
                        btnRemove.BorderColor = clrRedDanger;
                        return;
                    }
                    btnRemove.Enabled = false;
                    await SendPacketSafeAsync(TcpPacket.Create(PacketType.REMOVE_FRIEND_REQ, new AddFriendRequestDto
                    {
                        RequesterId = currentUserId,
                        TargetKeyword = u.Handle.TrimStart('@')
                    }));
                };
                row.Controls.Add(btnRemove);
            }
            else if (string.Equals(u.FriendStatus, "OutgoingPending", StringComparison.OrdinalIgnoreCase))
            {
                var btnPending = MakeBtn("Đã gửi", inner.Right - actionBtnW - 8, inner.Y + 17, actionBtnW, 36, 14, clrInputBg, clrTextMuted, clrBorderLight, 1, 8.2F);
                btnPending.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btnPending.Enabled = false;
                row.Controls.Add(btnPending);
            }
            else
            {
                var btnQuickAdd = MakeBtn("+ Kết bạn", inner.Right - actionBtnW - 8, inner.Y + 17, actionBtnW, 36, 14, clrPrimaryGreen, Color.White, clrPrimaryGreen, 0, 8.2F);
                btnQuickAdd.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btnQuickAdd.Click += async (s, e) =>
                {
                    btnQuickAdd.Enabled = false;
                    await SendPacketSafeAsync(TcpPacket.Create(PacketType.ADD_FRIEND_REQ, new AddFriendRequestDto
                    {
                        RequesterId = currentUserId,
                        TargetKeyword = u.Handle.TrimStart('@')
                    }));
                };
                row.Controls.Add(btnQuickAdd);
            }

            foreach (Control ctrl in row.Controls)
            {
                if (ctrl is Guna2Button b) b.BringToFront();
            }

            row.Resize += (s, e) =>
            {
                if (row.IsDisposed) return;
                Rectangle r = row.InnerCardBounds;
                int maxW = Math.Max(60, r.Width - 58 - reservedRightW - 8);
                if (!lblName.IsDisposed) lblName.Width = maxW;
                if (!lblSub.IsDisposed) lblSub.Width = maxW;
            };

            return row;
        }
    }
}