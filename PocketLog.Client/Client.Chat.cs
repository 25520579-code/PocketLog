using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Guna.UI2.WinForms;
using PocketLog.Shared;

namespace PocketLog.Client
{
    public partial class Client
    {
        private Panel pnlChatOverlay;
        private Panel chatBubbleHost;
        private AndroidOverlayScrollPanel chatScrollPanel;
        private Guna2TextBox txtChatInput;
        private Label lblChatPeerName;
        private Label lblChatPeerStatus;
        private Panel pnlChatPeerAvatar;
        private Panel pnlChatEmptyHint;
        private GradientPillButton btnFriendsTopRef;
        private int unreadChatCount = 0;
        private int chatNextBubbleY = 12;
        private int lastChatLayoutWidth = 0;
        private string lastRenderedChatSignature = "";

        /// <summary>Đếm số tin nhắn chưa đọc từ một người bạn cụ thể.</summary>
        private int GetUnreadCountFromPeer(int peerId)
        {
            if (peerId <= 0) return 0;
            return chatMessages.Count(m => m.SenderId == peerId && m.ReceiverId == currentUserId && !m.IsRead);
        }

        /// <summary>Mở màn hình chat trực tiếp (DM) kiểu Android với bạn bè.</summary>
        internal void OpenChatWindow(int peerId, string peerName, string restoreDraft = "")
        {
            if (peerId <= 0 || pnlMainContainer == null || pnlMainContainer.IsDisposed)
                return;

            CloseChatWindow();

            chatPeerId = peerId;
            chatPeerName = string.IsNullOrWhiteSpace(peerName) ? "Bạn bè" : peerName;

            bool markedAny = false;
            foreach (var m in chatMessages)
            {
                if (m.SenderId == peerId && m.ReceiverId == currentUserId && !m.IsRead)
                {
                    m.IsRead = true;
                    markedAny = true;
                }
            }
            if (markedAny)
            {
                _ = SendPacketSafeAsync(TcpPacket.Create(PacketType.MARK_CHAT_READ_REQ, new MarkChatReadRequestDto
                {
                    UserId = currentUserId,
                    PeerId = peerId
                }));
            }
            RecalcUnreadCount(refreshUiOnChange: true);

            pnlChatOverlay = new Panel
            {
                Bounds = pnlMainContainer.Bounds,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = clrAppBg
            };
            AttachEdgeResizeRedirector(pnlChatOverlay);
            this.Controls.Add(pnlChatOverlay);
            pnlChatOverlay.BringToFront();
            if (pnlDrawerBackdrop != null && !pnlDrawerBackdrop.IsDisposed && pnlDrawerBackdrop.Visible)
                pnlDrawerBackdrop.BringToFront();

            int ow = Math.Max(280, pnlChatOverlay.Width);
            int oh = Math.Max(260, pnlChatOverlay.Height);
            const int headerH = 62;
            const int inputBarH = 64;

            // ── Header ──────────────────────────────────────────────────────
            var pnlChatHeader = new ElevatedCardPanel(this)
            {
                Location = new Point(0, 0),
                Size = new Size(ow, headerH),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                CornerRadius = 0,
                ElevationLevel = 1,
                CardFillColor = clrCardBg,
                CardBorderColor = clrBorderLight,
                CardBorderThickness = 1,
                BackColor = clrAppBg
            };

            var btnBack = MakeBtn("", 10, 12, 36, 36, 18, clrInputBg, clrIndigo, clrBorderLight, 1);
            btnBack.Image = CreateVectorIcon(UiIcon.ChevronLeft, clrIndigo, 15);
            btnBack.ImageSize = new Size(15, 15);
            AttachControlImageDisposal(btnBack);
            btnBack.HoverState.FillColor = clrSoftGreenBg;
            btnBack.Click += (s, e) => CloseChatWindow();

            var avtPeer = new Panel
            {
                Location = new Point(54, 11),
                Size = new Size(38, 38),
                BackColor = Color.Transparent
            };
            pnlChatPeerAvatar = avtPeer;
            avtPeer.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var circle = new RectangleF(1f, 1f, 36f, 36f);
                Image peerAvt = myFriends.FirstOrDefault(f => f.UserId == chatPeerId)?.AvatarImage;
                Font initFont = GetCachedPaintFont(10F, FontStyle.Bold);
                PaintCircularAvatar(g, circle, peerAvt, GetAvatarInitial(chatPeerName), clrPrimaryGreen, initFont);
            };

            var lblPeerName = MakeLabel(chatPeerName, 100, 9, 10.5F, FontStyle.Bold, clrTextMain, Math.Max(80, ow - 120));
            SetControlFont(lblPeerName, FontBold(10.5F));
            lblPeerName.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblChatPeerName = lblPeerName;

            lblChatPeerStatus = MakeLabel("", 100, 33, 8.1F, FontStyle.Regular, clrTextMuted, Math.Max(80, ow - 120));
            lblChatPeerStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            UpdateChatHeaderOnlineStatus();

            pnlChatHeader.Controls.AddRange(new Control[] { btnBack, avtPeer, lblPeerName, lblChatPeerStatus });
            pnlChatOverlay.Controls.Add(pnlChatHeader);

            // ── Input bar ───────────────────────────────────────────────────
            int inputBarY = Math.Max(headerH + 60, oh - inputBarH);
            var pnlInputBar = new ElevatedCardPanel(this)
            {
                Location = new Point(0, inputBarY),
                Size = new Size(ow, inputBarH),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                CornerRadius = 0,
                ElevationLevel = 1,
                CardFillColor = clrCardBg,
                CardBorderColor = clrBorderLight,
                CardBorderThickness = 1,
                BackColor = clrAppBg
            };

            int sendBtnW = 46;
            int txtW = Math.Max(80, ow - 20 - sendBtnW - 8);
            txtChatInput = MakeTextBox(restoreDraft ?? "", "Nhắn tin...", 10, 12, txtW, 40, clrInputBg);
            txtChatInput.BorderRadius = 20;
            txtChatInput.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            txtChatInput.MaxLength = 2000;

            var btnSend = MakeBtn("", 10 + txtW + 8, 12, sendBtnW, 40, 20, clrPrimaryGreen, Color.White, clrPrimaryGreen, 0);
            btnSend.Image = CreateVectorIcon(UiIcon.Send, Color.White, 16);
            btnSend.ImageSize = new Size(16, 16);
            btnSend.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            AttachControlImageDisposal(btnSend);
            btnSend.HoverState.FillColor = clrAccentSecondary;

            async Task DoSendAsync()
            {
                if (txtChatInput == null || txtChatInput.IsDisposed) return;
                string content = txtChatInput.Text.Trim();
                if (string.IsNullOrEmpty(content) || chatPeerId <= 0) return;

                txtChatInput.Text = "";
                var optimistic = new ChatMessageDto
                {
                    MessageId = -1,
                    SenderId = currentUserId,
                    SenderName = currentFullName,
                    ReceiverId = peerId,
                    Content = content,
                    IsRead = false,
                    CreatedAt = DateTime.Now.ToString("HH:mm dd/MM")
                };
                chatMessages.Add(optimistic);
                AppendChatBubble(optimistic);
                ScrollChatToBottom();

                await SendPacketSafeAsync(TcpPacket.Create(PacketType.SEND_CHAT_REQ, new SendChatRequestDto
                {
                    SenderId = currentUserId,
                    ReceiverId = peerId,
                    Content = content
                }));
            }

            btnSend.Click += async (s, e) => await DoSendAsync();
            txtChatInput.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    await DoSendAsync();
                }
            };

            pnlInputBar.Controls.AddRange(new Control[] { txtChatInput, btnSend });
            pnlChatOverlay.Controls.Add(pnlInputBar);

            // ── Bubble scroll area ──────────────────────────────────────────
            int bubbleAreaH = Math.Max(60, inputBarY - headerH);
            chatScrollPanel = new AndroidOverlayScrollPanel(this)
            {
                Location = new Point(0, headerH),
                Size = new Size(ow, bubbleAreaH),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                CenterColumnMode = true,
                MaxContentWidth = MaxColWidth,
                BackColor = clrAppBg
            };
            chatScrollPanel.SyncLayout();
            chatBubbleHost = chatScrollPanel.ContentHost;
            chatBubbleHost.BackColor = clrAppBg;
            lastChatLayoutWidth = chatBubbleHost.Width;

            pnlChatOverlay.Controls.Add(chatScrollPanel);

            pnlChatOverlay.Resize += (s, e) =>
            {
                if (pnlChatOverlay == null || pnlChatOverlay.IsDisposed) return;
                int nw = pnlChatOverlay.Width;
                int nh = pnlChatOverlay.Height;
                if (nw <= 0 || nh <= 0) return;

                pnlChatHeader.Width = nw;
                pnlInputBar.SetBounds(0, Math.Max(headerH + 40, nh - inputBarH), nw, inputBarH);
                int curTxtW = Math.Max(80, nw - 20 - sendBtnW - 8);
                if (txtChatInput != null && !txtChatInput.IsDisposed)
                    txtChatInput.SetBounds(10, 12, curTxtW, 40);
                btnSend.SetBounds(10 + curTxtW + 8, 12, sendBtnW, 40);

                chatScrollPanel.SetBounds(0, headerH, nw, Math.Max(40, nh - headerH - inputBarH));
                chatScrollPanel.SyncLayout();

                if (chatPeerId > 0 && chatBubbleHost != null && !chatBubbleHost.IsDisposed &&
                    Math.Abs(chatBubbleHost.Width - lastChatLayoutWidth) >= 12)
                {
                    lastChatLayoutWidth = chatBubbleHost.Width;
                    RebuildChatBubbles(chatPeerId);
                    ScrollChatToBottom();
                }
            };
            pnlMainContainer.SizeChanged += ChatOverlay_ParentBoundsChanged;
            pnlMainContainer.LocationChanged += ChatOverlay_ParentBoundsChanged;

            RebuildChatBubbles(peerId);
            ScrollChatToBottom();
            txtChatInput.Focus();
        }

        private void UpdateChatHeaderOnlineStatus()
        {
            if (lblChatPeerStatus == null || lblChatPeerStatus.IsDisposed || chatPeerId <= 0)
                return;
            bool isPeerOnline = myFriends.Any(f => f.UserId == chatPeerId && f.IsOnline);
            lblChatPeerStatus.Text = isPeerOnline ? "● Đang hoạt động" : "○ Ngoại tuyến";
            lblChatPeerStatus.ForeColor = isPeerOnline ? CurrentTheme.Success : clrTextMuted;
        }

        private void ChatOverlay_ParentBoundsChanged(object sender, EventArgs e)
        {
            if (pnlChatOverlay == null || pnlChatOverlay.IsDisposed || pnlMainContainer == null || pnlMainContainer.IsDisposed)
                return;
            pnlChatOverlay.Bounds = pnlMainContainer.Bounds;
        }

        /// <summary>Làm mới theme khi người dùng đổi Light/Dark trong lúc đang mở chat.</summary>
        private void RefreshChatOverlayTheme()
        {
            if (chatPeerId <= 0 || pnlChatOverlay == null || pnlChatOverlay.IsDisposed)
                return;

            int pid = chatPeerId;
            string pname = chatPeerName;
            string draft = (txtChatInput != null && !txtChatInput.IsDisposed) ? txtChatInput.Text : "";
            OpenChatWindow(pid, pname, draft);
        }

        /// <summary>Cập nhật UI chat nếu đang mở khi nhận SYNC_RES từ server.</summary>
        private void RefreshOpenChatOnSync()
        {
            if (chatPeerId <= 0 || pnlChatOverlay == null || pnlChatOverlay.IsDisposed)
                return;

            var matchedFriend = myFriends.FirstOrDefault(f => f.UserId == chatPeerId);
            if (matchedFriend == null)
            {
                CloseChatWindow();
                return;
            }

            chatPeerName = matchedFriend.Name;
            if (lblChatPeerName != null && !lblChatPeerName.IsDisposed && lblChatPeerName.Text != chatPeerName)
                lblChatPeerName.Text = chatPeerName;
            pnlChatPeerAvatar?.Invalidate();
            UpdateChatHeaderOnlineStatus();

            var peerMsgs = chatMessages.Where(m =>
                (m.SenderId == currentUserId && m.ReceiverId == chatPeerId) ||
                (m.SenderId == chatPeerId && m.ReceiverId == currentUserId)).ToList();
            int lastId = peerMsgs.Count > 0 ? peerMsgs[^1].MessageId : 0;
            string sig = $"{chatPeerId}:{peerMsgs.Count}:{lastId}:{chatBubbleHost?.Width ?? 0}";
            if (!string.Equals(sig, lastRenderedChatSignature, StringComparison.Ordinal))
            {
                RebuildChatBubbles(chatPeerId);
                ScrollChatToBottom();
            }
        }

        /// <summary>Đóng cửa sổ chat overlay.</summary>
        internal void CloseChatWindow()
        {
            if (pnlMainContainer != null && !pnlMainContainer.IsDisposed)
            {
                pnlMainContainer.SizeChanged -= ChatOverlay_ParentBoundsChanged;
                pnlMainContainer.LocationChanged -= ChatOverlay_ParentBoundsChanged;
            }

            if (pnlChatOverlay != null && !pnlChatOverlay.IsDisposed)
            {
                pnlChatOverlay.Visible = false;
                this.Controls.Remove(pnlChatOverlay);
                try { pnlChatOverlay.Dispose(); } catch { }
            }
            pnlChatOverlay = null;
            chatScrollPanel = null;
            chatBubbleHost = null;
            txtChatInput = null;
            lblChatPeerName = null;
            lblChatPeerStatus = null;
            pnlChatPeerAvatar = null;
            pnlChatEmptyHint = null;
            chatPeerId = 0;
            chatPeerName = "";
            chatNextBubbleY = 12;
        }

        /// <summary>Xử lý tin nhắn đẩy thời gian thực từ server.</summary>
        private void OnChatMessageReceived(ChatMessageDto msg)
        {
            if (msg == null) return;

            if (msg.MessageId > 0 && chatMessages.Any(m => m.MessageId == msg.MessageId))
                return;

            // Khớp và thay thế tin nhắn optimistic vừa gửi để tránh trùng lặp bubble
            if (msg.SenderId == currentUserId)
            {
                var opt = chatMessages.FirstOrDefault(m =>
                    m.MessageId == -1 &&
                    m.SenderId == currentUserId &&
                    m.ReceiverId == msg.ReceiverId &&
                    string.Equals(m.Content, msg.Content, StringComparison.Ordinal));

                if (opt != null)
                {
                    opt.MessageId = msg.MessageId;
                    opt.CreatedAt = msg.CreatedAt;
                    opt.IsRead = msg.IsRead;
                    if (chatPeerId > 0 && msg.ReceiverId == chatPeerId && pnlChatOverlay != null && !pnlChatOverlay.IsDisposed)
                    {
                        RebuildChatBubbles(chatPeerId);
                        ScrollChatToBottom();
                    }
                    return;
                }
            }

            bool isIncomingForActiveChat = chatPeerId > 0 && msg.SenderId == chatPeerId && msg.ReceiverId == currentUserId;
            bool isOutgoingForActiveChat = chatPeerId > 0 && msg.SenderId == currentUserId && msg.ReceiverId == chatPeerId;

            if (isIncomingForActiveChat)
                msg.IsRead = true;

            chatMessages.Add(msg);

            if (isIncomingForActiveChat || isOutgoingForActiveChat)
            {
                AppendChatBubble(msg);
                ScrollChatToBottom();

                if (isIncomingForActiveChat)
                {
                    _ = SendPacketSafeAsync(TcpPacket.Create(PacketType.MARK_CHAT_READ_REQ, new MarkChatReadRequestDto
                    {
                        UserId = currentUserId,
                        PeerId = msg.SenderId
                    }));
                }
            }
            else
            {
                RecalcUnreadCount(refreshUiOnChange: true);
            }
        }

        private void RecalcUnreadCount(bool refreshUiOnChange = true)
        {
            int newCount = chatMessages.Count(m => m.SenderId != currentUserId && m.ReceiverId == currentUserId && !m.IsRead);
            unreadChatCount = newCount;
            if (refreshUiOnChange)
                UpdateFriendsBadge();
        }

        private void UpdateFriendsBadge()
        {
            int totalBadge = incomingFriendRequests.Count + unreadChatCount;
            if (btnFriendsTopRef != null && !btnFriendsTopRef.IsDisposed)
            {
                btnFriendsTopRef.BadgeCount = totalBadge;
                btnFriendsTopRef.BadgeFillColor = clrRedDanger;
                btnFriendsTopRef.BadgeHaloColor = clrCardBg;
                btnFriendsTopRef.Invalidate();
            }

            if (pnlDrawerBackdrop != null && !pnlDrawerBackdrop.IsDisposed && pnlDrawerBackdrop.Visible)
            {
                RenderFriendsDrawerContent(currentFriendsSearchKeyword);
            }
        }

        /// <summary>Dựng lại toàn bộ bong bóng tin nhắn cho cuộc trò chuyện với peerId.</summary>
        private void RebuildChatBubbles(int peerId)
        {
            if (chatBubbleHost == null || chatBubbleHost.IsDisposed) return;

            RunWithoutRedraw(chatBubbleHost, () =>
            {
                var old = chatBubbleHost.Controls.Cast<Control>().ToList();
                chatBubbleHost.Controls.Clear();
                foreach (var c in old) { try { c.Dispose(); } catch { } }
                pnlChatEmptyHint = null;

                var msgs = chatMessages
                    .Where(m => (m.SenderId == currentUserId && m.ReceiverId == peerId)
                             || (m.SenderId == peerId && m.ReceiverId == currentUserId))
                    .OrderBy(m => m.MessageId <= 0 ? int.MaxValue : m.MessageId)
                    .ToList();

                chatNextBubbleY = 12;
                int lastId = msgs.Count > 0 ? msgs[^1].MessageId : 0;
                lastRenderedChatSignature = $"{peerId}:{msgs.Count}:{lastId}:{chatBubbleHost.Width}";
                if (msgs.Count == 0)
                {
                    pnlChatEmptyHint = BuildChatEmptyState(chatBubbleHost.Width);
                    chatBubbleHost.Controls.Add(pnlChatEmptyHint);
                    chatBubbleHost.Height = Math.Max(chatScrollPanel?.Height ?? 200, pnlChatEmptyHint.Bottom + 24);
                }
                else
                {
                    foreach (var msg in msgs)
                    {
                        chatNextBubbleY = AppendBubbleAt(msg, chatNextBubbleY);
                    }
                    chatBubbleHost.Height = Math.Max(chatScrollPanel?.Height ?? 200, chatNextBubbleY + 14);
                }
            }, performLayout: false);
            chatScrollPanel?.SyncLayout();
        }

        private Panel BuildChatEmptyState(int hostWidth)
        {
            int cw = Math.Clamp(hostWidth - 24, 220, 380);
            int cx = Math.Max(12, (hostWidth - cw) / 2);
            var card = new ElevatedCardPanel(this)
            {
                Location = new Point(cx, 32),
                Size = new Size(cw, 118),
                CornerRadius = 20,
                ElevationLevel = 1,
                CardFillColor = clrCardBg,
                CardBorderColor = clrBorderLight,
                CardBorderThickness = 1,
                BackColor = clrAppBg
            };

            Rectangle inner = card.InnerCardBounds;
            var iconBadge = MakeSoftIconBadge(UiIcon.Chat, inner.X + (inner.Width - 36) / 2, inner.Y + 12, 36, 12,
                clrSoftGreenBg, isDarkMode ? clrAccentSecondary : clrPrimaryGreen);
            var lblTitle = MakeLabel($"Bắt đầu trò chuyện với {chatPeerName}", inner.X + 12, inner.Y + 56, 9.2F, FontStyle.Bold, clrTextMain, inner.Width - 24);
            lblTitle.TextAlign = ContentAlignment.MiddleCenter;
            var lblHint = MakeLabel("Tin nhắn được đồng bộ trực tiếp theo thời gian thực.", inner.X + 12, inner.Y + 80, 8.0F, FontStyle.Regular, clrTextMuted, inner.Width - 24);
            lblHint.TextAlign = ContentAlignment.MiddleCenter;

            card.Controls.AddRange(new Control[] { iconBadge, lblTitle, lblHint });
            return card;
        }

        /// <summary>Thêm một bong bóng mới vào cuối danh sách mà không cần rebuild toàn bộ.</summary>
        private void AppendChatBubble(ChatMessageDto msg)
        {
            if (chatBubbleHost == null || chatBubbleHost.IsDisposed) return;

            if (pnlChatEmptyHint != null)
            {
                chatBubbleHost.Controls.Remove(pnlChatEmptyHint);
                try { pnlChatEmptyHint.Dispose(); } catch { }
                pnlChatEmptyHint = null;
                chatNextBubbleY = 12;
            }

            chatNextBubbleY = AppendBubbleAt(msg, chatNextBubbleY);
            chatBubbleHost.Height = Math.Max(chatScrollPanel?.Height ?? 200, chatNextBubbleY + 14);
            chatScrollPanel?.SyncLayout();
        }

        private void ScrollChatToBottom()
        {
            if (chatScrollPanel == null || chatScrollPanel.IsDisposed) return;
            chatScrollPanel.SyncLayout();
            int maxOff = Math.Max(0, (chatBubbleHost?.Height ?? 0) - chatScrollPanel.Height);
            chatScrollPanel.SetScrollOffset(maxOff, animate: false);
        }

        /// <summary>Tạo và thêm một bubble tại tọa độ y, trả về tọa độ y kế tiếp.</summary>
        private int AppendBubbleAt(ChatMessageDto msg, int y)
        {
            if (chatBubbleHost == null || chatBubbleHost.IsDisposed) return y;

            bool isMine = msg.SenderId == currentUserId;
            int hostW = Math.Max(220, chatBubbleHost.Width);
            int maxBw = Math.Max(140, hostW - 24);
            int bubbleMaxW = Math.Max(110, (int)(maxBw * 0.74f));
            const int padH = 12;
            const int padV = 8;

            string body = msg.Content ?? "";
            string ts = msg.CreatedAt ?? "";
            if (ts.Length > 11) ts = ts[^11..];

            Font fnt = GetCachedPaintFont(9.4F);
            Size textSz = TextRenderer.MeasureText(body, fnt, new Size(Math.Max(60, bubbleMaxW - padH * 2), 4000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            Font ftTs = GetCachedPaintFont(7.4F);
            Size tsSz = TextRenderer.MeasureText(ts, ftTs, new Size(bubbleMaxW, 30),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            int bw = Math.Clamp(Math.Max(textSz.Width, tsSz.Width) + padH * 2 + 8, 86, bubbleMaxW);
            int bh = Math.Max(48, textSz.Height + padV * 2 + 18);
            int bx = isMine ? Math.Max(12, hostW - bw - 12) : 12;

            var pnlBubble = new Panel
            {
                Location = new Point(bx, y),
                Size = new Size(bw, bh),
                BackColor = Color.Transparent
            };

            Color bubbleFill = isMine ? (isDarkMode ? Color.FromArgb(79, 70, 229) : clrPrimaryGreen) : clrCardBg;
            Color bubbleBorder = isMine ? bubbleFill : clrBorderLight;
            Color textColor = isMine ? Color.White : clrTextMain;
            Color timeColor = isMine ? Color.FromArgb(235, 224, 231, 255) : clrTextMuted;

            pnlBubble.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                var rect = new RectangleF(0.5f, 0.5f, Math.Max(4f, bw - 1.5f), Math.Max(4f, bh - 1.5f));
                using (var path = RoundedChatBubblePath(rect, 16f, isMine))
                {
                    using (var br = new SolidBrush(bubbleFill))
                        g.FillPath(br, path);
                    if (!isMine)
                    {
                        using var pen = new Pen(bubbleBorder, 1f);
                        g.DrawPath(pen, path);
                    }
                }

                var contentRect = new Rectangle(padH, padV, Math.Max(20, bw - padH * 2), Math.Max(14, bh - padV * 2 - 15));
                TextRenderer.DrawText(g, body, fnt, contentRect, textColor,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Top | TextFormatFlags.NoPrefix);

                if (!string.IsNullOrEmpty(ts))
                {
                    var tsRect = new Rectangle(padH, bh - 18, Math.Max(20, bw - padH * 2), 14);
                    TextRenderer.DrawText(g, ts, ftTs, tsRect, timeColor,
                        TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            };

            chatBubbleHost.Controls.Add(pnlBubble);
            return y + bh + 8;
        }

        private static GraphicsPath RoundedChatBubblePath(RectangleF rect, float radius, bool isMine)
        {
            float l = rect.Left, t = rect.Top, r = rect.Right, b = rect.Bottom;
            float d = Math.Max(4f, Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height)));
            float dt = Math.Max(2f, Math.Min(8f, d * 0.5f));
            var path = new GraphicsPath();

            if (isMine)
            {
                path.AddArc(l, t, d, d, 180, 90);
                path.AddArc(r - d, t, d, d, 270, 90);
                path.AddArc(r - dt, b - dt, dt, dt, 0, 90);
                path.AddArc(l, b - d, d, d, 90, 90);
            }
            else
            {
                path.AddArc(l, t, d, d, 180, 90);
                path.AddArc(r - d, t, d, d, 270, 90);
                path.AddArc(r - d, b - d, d, d, 0, 90);
                path.AddArc(l, b - dt, dt, dt, 90, 90);
            }
            path.CloseFigure();
            return path;
        }
    }
}
