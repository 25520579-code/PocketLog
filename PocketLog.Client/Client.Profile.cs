using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Guna.UI2.WinForms;
using PocketLog.Shared;

namespace PocketLog.Client
{
    public partial class Client
    {
        private Form activeUserMenuPopup;
        private DateTime lastUserMenuClosedUtc = DateTime.MinValue;
        private TaskCompletionSource<UpdateProfileResponseDto> pendingProfileUpdateTcs;

        private void ToggleUserProfileMenu()
        {
            if (currentUserId <= 0 || pnlHeaderUserChip == null || pnlHeaderUserChip.IsDisposed || !pnlHeaderUserChip.Visible)
                return;

            if (activeUserMenuPopup != null && !activeUserMenuPopup.IsDisposed)
            {
                activeUserMenuPopup.Close();
                return;
            }

            if ((DateTime.UtcNow - lastUserMenuClosedUtc).TotalMilliseconds < 220)
                return;

            ShowUserProfileMenuPopup();
        }

        private void CloseUserProfileMenu()
        {
            if (activeUserMenuPopup != null && !activeUserMenuPopup.IsDisposed)
            {
                try { activeUserMenuPopup.Close(); } catch { }
            }
            activeUserMenuPopup = null;
        }

        private void ShowUserProfileMenuPopup()
        {
            CloseUserProfileMenu();
            AppPalette theme = CurrentTheme;
            Color accentText = isDarkMode ? clrAccentSecondary : clrPrimaryGreen;

            const int menuW = 248;
            const int headerH = 62;
            const int itemH = 44;
            const int pad = 8;
            int menuH = pad + headerH + 8 + (itemH * 3) + 6 + pad;

            var popup = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                BackColor = clrCardBg,
                KeyPreview = true,
                ClientSize = new Size(menuW, menuH)
            };

            var borderless = new Guna2BorderlessForm
            {
                ContainerControl = popup,
                BorderRadius = 18,
                ResizeForm = false,
                DragForm = false,
                HasFormShadow = false
            };

            var card = new Guna2Panel
            {
                Dock = DockStyle.Fill,
                BorderRadius = 18,
                FillColor = clrCardBg,
                BorderColor = clrBorderLight,
                BorderThickness = 1,
                BackColor = clrCardBg,
                UseTransparentBackground = false
            };
            popup.Controls.Add(card);

            // Header tóm tắt thông tin tài khoản hiện tại
            var pnlSummary = new Panel
            {
                Location = new Point(pad, pad),
                Size = new Size(menuW - pad * 2, headerH),
                BackColor = Color.Transparent
            };

            var avtPreview = new Panel
            {
                Location = new Point(6, 11),
                Size = new Size(40, 40),
                BackColor = Color.Transparent
            };
            string displayName = string.IsNullOrWhiteSpace(currentFullName) ? "Người dùng" : currentFullName.Trim();
            string cleanHandle = string.IsNullOrWhiteSpace(currentUsername) ? "" : $"@{currentUsername.Trim().TrimStart('@')}";
            string initial = GetAvatarInitial(displayName);
            avtPreview.Paint += (s, e) =>
            {
                Font f = GetCachedPaintFont(10F, FontStyle.Bold);
                PaintCircularAvatar(e.Graphics, new RectangleF(1f, 1f, 38f, 38f), currentAvatarImage, initial, clrPrimaryGreen, f);
            };

            var lblName = MakeLabel(displayName, 54, 10, 9.6F, FontStyle.Bold, clrTextMain, menuW - pad * 2 - 62);
            var lblId = MakeLabel(string.IsNullOrEmpty(cleanHandle) ? $"ID #{currentUserId}" : cleanHandle, 54, 33, 8.2F, FontStyle.Regular, clrTextMuted, menuW - pad * 2 - 62);
            pnlSummary.Controls.AddRange(new Control[] { avtPreview, lblName, lblId });
            card.Controls.Add(pnlSummary);

            var divider = new Panel
            {
                Location = new Point(pad + 6, pad + headerH + 2),
                Size = new Size(menuW - (pad + 6) * 2, 1),
                BackColor = clrBorderLight
            };
            card.Controls.Add(divider);

            int nextY = divider.Bottom + 6;

            void AddMenuItem(UiIcon icon, string title, Action onClick)
            {
                var btn = new Guna2Button
                {
                    Text = "   " + title,
                    Location = new Point(pad, nextY),
                    Size = new Size(menuW - pad * 2, itemH),
                    BorderRadius = 12,
                    FillColor = clrCardBg,
                    ForeColor = clrTextMain,
                    Font = FontMedium(9.2F),
                    TextAlign = HorizontalAlignment.Left,
                    ImageAlign = HorizontalAlignment.Left,
                    ImageOffset = new Point(8, 0),
                    TextOffset = new Point(6, 0),
                    ImageSize = new Size(17, 17),
                    Image = CreateVectorIcon(icon, accentText, 17),
                    UseTransparentBackground = false,
                    Cursor = Cursors.Hand
                };
                btn.HoverState.FillColor = clrSoftGreenBg;
                btn.HoverState.ForeColor = accentText;
                AttachControlImageDisposal(btn);

                btn.Click += (s, e) =>
                {
                    CloseUserProfileMenu();
                    onClick();
                };
                card.Controls.Add(btn);
                nextY += itemH + 2;
            }

            AddMenuItem(UiIcon.Edit, "Đổi tên", ShowEditDisplayNameDialog);
            AddMenuItem(UiIcon.IdBadge, "Đổi ID", ShowEditUserIdDialog);
            AddMenuItem(UiIcon.Camera, "Đổi avatar", ShowEditAvatarDialog);

            Point chipScreen = pnlHeaderUserChip.PointToScreen(Point.Empty);
            int targetX = chipScreen.X + pnlHeaderUserChip.Width - menuW;
            int targetY = chipScreen.Y + pnlHeaderUserChip.Height + 6;

            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            targetX = Math.Clamp(targetX, workArea.Left + 6, Math.Max(workArea.Left + 6, workArea.Right - menuW - 6));
            targetY = Math.Clamp(targetY, workArea.Top + 6, Math.Max(workArea.Top + 6, workArea.Bottom - menuH - 6));
            popup.Location = new Point(targetX, targetY);

            popup.Deactivate += (s, e) =>
            {
                lastUserMenuClosedUtc = DateTime.UtcNow;
                if (!popup.IsDisposed) popup.Close();
            };
            popup.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    popup.Close();
                }
            };
            popup.FormClosed += (s, e) =>
            {
                lastUserMenuClosedUtc = DateTime.UtcNow;
                if (ReferenceEquals(activeUserMenuPopup, popup))
                    activeUserMenuPopup = null;
            };
            popup.Disposed += (s, e) =>
            {
                try { borderless.Dispose(); } catch { }
            };

            activeUserMenuPopup = popup;
            popup.Show(this);
        }

        private async Task<UpdateProfileResponseDto> SendProfileUpdateAndWaitAsync(UpdateProfileRequestDto req)
        {
            if (!isConnected || netStream == null || currentUserId <= 0)
            {
                return new UpdateProfileResponseDto { Success = false, Message = "Chưa kết nối tới Server!" };
            }

            var tcs = new TaskCompletionSource<UpdateProfileResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingProfileUpdateTcs?.TrySetCanceled();
            pendingProfileUpdateTcs = tcs;

            try
            {
                req.UserId = currentUserId;
                await SendPacketSafeAsync(TcpPacket.Create(PacketType.UPDATE_PROFILE_REQ, req));
                Task completed = await Task.WhenAny(tcs.Task, Task.Delay(10000));
                if (completed == tcs.Task && tcs.Task.IsCompletedSuccessfully)
                    return await tcs.Task;

                return new UpdateProfileResponseDto { Success = false, Message = "Máy chủ không phản hồi (có thể Server đang chạy bản cũ chưa cập nhật). Vui lòng kiểm tra Server!" };
            }
            catch
            {
                return new UpdateProfileResponseDto { Success = false, Message = "Không thể gửi yêu cầu tới Server!" };
            }
            finally
            {
                if (ReferenceEquals(pendingProfileUpdateTcs, tcs))
                    pendingProfileUpdateTcs = null;
            }
        }

        private void ShowEditDisplayNameDialog()
        {
            ShowSingleTextProfileDialog(
                icon: UiIcon.Edit,
                title: "Đổi tên hiển thị",
                subtitle: "Tên mới sẽ hiển thị với bạn bè, trong bảng tin và cuộc trò chuyện.",
                fieldLabel: "Tên hiển thị mới",
                initialValue: currentFullName,
                placeholder: "Nhập tên hiển thị...",
                saveText: "Lưu tên",
                livePreviewBuilder: null,
                onSubmit: async rawValue =>
                {
                    string cleanName = (rawValue ?? "").Replace(" (Bạn)", "").Trim();
                    if (string.IsNullOrWhiteSpace(cleanName))
                        return (false, "Tên hiển thị không được để trống!");
                    if (cleanName.Length > 100)
                        return (false, "Tên hiển thị tối đa 100 ký tự!");
                    if (string.Equals(cleanName, currentFullName, StringComparison.Ordinal))
                        return (true, "");

                    var res = await SendProfileUpdateAndWaitAsync(new UpdateProfileRequestDto
                    {
                        UpdateFullName = true,
                        NewFullName = cleanName
                    });
                    return (res.Success, res.Message);
                });
        }

        private void ShowEditUserIdDialog()
        {
            ShowSingleTextProfileDialog(
                icon: UiIcon.IdBadge,
                title: "Đổi ID người dùng",
                subtitle: "ID dùng để đăng nhập và để bạn bè tìm kiếm bạn qua @ID.",
                fieldLabel: "ID người dùng mới",
                initialValue: currentUsername,
                placeholder: "Nhập ID (vd: minhtuan99)...",
                saveText: "Lưu ID",
                livePreviewBuilder: raw =>
                {
                    string normalized = (raw ?? "").Trim().TrimStart('@').ToLowerInvariant().Replace(" ", "");
                    return string.IsNullOrEmpty(normalized) ? "ID hiển thị: (chưa hợp lệ)" : $"ID hiển thị: @{normalized}";
                },
                onSubmit: async rawValue =>
                {
                    string normalized = (rawValue ?? "").Trim().TrimStart('@').ToLowerInvariant().Replace(" ", "");
                    if (string.IsNullOrWhiteSpace(normalized) || normalized.Length < 2)
                        return (false, "ID người dùng phải có ít nhất 2 ký tự (không khoảng trắng)!");
                    if (normalized.Length > 50)
                        return (false, "ID người dùng tối đa 50 ký tự!");
                    if (string.Equals(normalized, (currentUsername ?? "").Trim().TrimStart('@').ToLowerInvariant(), StringComparison.Ordinal))
                        return (true, "");

                    var res = await SendProfileUpdateAndWaitAsync(new UpdateProfileRequestDto
                    {
                        UpdateUsername = true,
                        NewUsername = normalized
                    });
                    return (res.Success, res.Message);
                });
        }

        private void ShowSingleTextProfileDialog(
            UiIcon icon,
            string title,
            string subtitle,
            string fieldLabel,
            string initialValue,
            string placeholder,
            string saveText,
            Func<string, string> livePreviewBuilder,
            Func<string, Task<(bool Success, string Message)>> onSubmit)
        {
            Color accentText = isDarkMode ? clrAccentSecondary : clrPrimaryGreen;
            int hostW = Math.Max(340, this.ClientSize.Width);
            int cardW = Math.Clamp(hostW - 48, 320, 440);
            const int padX = 22;

            using var modal = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                BackColor = clrCardBg,
                KeyPreview = true
            };

            var modalBorderless = new Guna2BorderlessForm
            {
                ContainerControl = modal,
                BorderRadius = 24,
                ResizeForm = false,
                DragForm = false,
                HasFormShadow = false
            };

            var card = new Guna2Panel
            {
                Dock = DockStyle.Fill,
                BorderRadius = 24,
                FillColor = clrCardBg,
                BorderColor = clrBorderLight,
                BorderThickness = 1,
                BackColor = clrCardBg,
                UseTransparentBackground = false
            };
            modal.Controls.Add(card);

            var badge = MakeSoftIconBadge(icon, padX, 22, 42, 14, clrSoftGreenBg, accentText);
            var lblTitle = MakeLabel(title, badge.Right + 12, 22, 11F, FontStyle.Bold, clrTextMain, cardW - badge.Right - 12 - padX);
            SetControlFont(lblTitle, FontBold(11F));
            lblTitle.Height = Math.Max(24, badge.Height);
            lblTitle.TextAlign = ContentAlignment.MiddleLeft;

            int contentW = cardW - padX * 2;
            var lblSub = MakeLabel(subtitle, padX, badge.Bottom + 10, 8.8F, FontStyle.Regular, clrTextMuted, contentW, lines: 2);
            var lblField = MakeLabel(fieldLabel, padX, lblSub.Bottom + 12, 9.2F, FontStyle.Bold, clrTextMain, contentW);

            var txtInput = MakeTextBox(initialValue ?? "", placeholder, padX, lblField.Bottom + 6, contentW, 44, clrInputBg);
            txtInput.BorderRadius = 14;

            int nextY = txtInput.Bottom + 8;
            Label lblPreview = null;
            if (livePreviewBuilder != null)
            {
                lblPreview = MakeLabel(livePreviewBuilder(txtInput.Text), padX, nextY, 8.4F, FontStyle.Bold, accentText, contentW);
                txtInput.TextChanged += (s, e) => lblPreview.Text = livePreviewBuilder(txtInput.Text);
                nextY = lblPreview.Bottom + 4;
            }

            var lblStatus = MakeLabel("", padX, nextY, 8.4F, FontStyle.Regular, clrRedDanger, contentW, lines: 2);
            lblStatus.Visible = false;

            int btnY = nextY + 26;
            int saveBtnW = Math.Max(114, MeasurePillBtnWidth(saveText, 9.0F, 14));
            int cancelBtnW = Math.Max(88, MeasurePillBtnWidth("Hủy", 9.0F, 14));

            var btnSave = MakeBtn(saveText, cardW - padX - saveBtnW, btnY, saveBtnW, 40, 14, clrPrimaryGreen, Color.White, clrPrimaryGreen, 0, 9.0F);
            var btnCancel = MakeBtn("Hủy", btnSave.Left - 10 - cancelBtnW, btnY, cancelBtnW, 40, 14, clrInputBg, clrTextMain, clrBorderLight, 1, 9.0F);
            btnCancel.HoverState.FillColor = clrBorderLight;

            int cardH = btnSave.Bottom + 22;
            modal.ClientSize = new Size(cardW, cardH);
            modal.Location = new Point(
                this.Left + Math.Max(0, (this.Width - cardW) / 2),
                this.Top + Math.Max(0, (this.Height - cardH) / 2));

            card.Controls.AddRange(new Control[] { badge, lblTitle, lblSub, lblField, txtInput, lblStatus, btnCancel, btnSave });
            if (lblPreview != null) card.Controls.Add(lblPreview);

            bool isSubmitting = false;
            async Task TriggerSubmitAsync()
            {
                if (isSubmitting || modal.IsDisposed) return;
                isSubmitting = true;
                btnSave.Enabled = false;
                btnCancel.Enabled = false;
                txtInput.Enabled = false;
                string prevSaveText = btnSave.Text;
                btnSave.Text = "Đang lưu...";
                lblStatus.Visible = false;

                var result = await onSubmit(txtInput.Text);
                if (modal.IsDisposed) return;

                if (result.Success)
                {
                    modal.DialogResult = DialogResult.OK;
                    modal.Close();
                    return;
                }

                lblStatus.Text = string.IsNullOrWhiteSpace(result.Message) ? "Cập nhật thất bại!" : result.Message;
                lblStatus.ForeColor = clrRedDanger;
                lblStatus.Visible = true;
                btnSave.Text = prevSaveText;
                btnSave.Enabled = true;
                btnCancel.Enabled = true;
                txtInput.Enabled = true;
                txtInput.Focus();
                isSubmitting = false;
            }

            btnCancel.Click += (s, e) =>
            {
                if (isSubmitting) return;
                modal.DialogResult = DialogResult.Cancel;
                modal.Close();
            };
            btnSave.Click += async (s, e) => await TriggerSubmitAsync();
            modal.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && !isSubmitting)
                {
                    e.Handled = true;
                    modal.DialogResult = DialogResult.Cancel;
                    modal.Close();
                }
                else if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    await TriggerSubmitAsync();
                }
            };
            modal.Shown += (s, e) =>
            {
                txtInput.Focus();
                txtInput.SelectAll();
            };

            modal.ShowDialog(this);
            modalBorderless.Dispose();
        }

        private void ShowEditAvatarDialog()
        {
            Color accentText = isDarkMode ? clrAccentSecondary : clrPrimaryGreen;
            int hostW = Math.Max(340, this.ClientSize.Width);
            int cardW = Math.Clamp(hostW - 48, 320, 440);
            const int padX = 22;

            using var modal = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                BackColor = clrCardBg,
                KeyPreview = true
            };

            var modalBorderless = new Guna2BorderlessForm
            {
                ContainerControl = modal,
                BorderRadius = 24,
                ResizeForm = false,
                DragForm = false,
                HasFormShadow = false
            };

            var card = new Guna2Panel
            {
                Dock = DockStyle.Fill,
                BorderRadius = 24,
                FillColor = clrCardBg,
                BorderColor = clrBorderLight,
                BorderThickness = 1,
                BackColor = clrCardBg,
                UseTransparentBackground = false
            };
            modal.Controls.Add(card);

            var badge = MakeSoftIconBadge(UiIcon.Camera, padX, 22, 42, 14, clrSoftGreenBg, accentText);
            var lblTitle = MakeLabel("Đổi ảnh đại diện", badge.Right + 12, 22, 11F, FontStyle.Bold, clrTextMain, cardW - badge.Right - 12 - padX);
            SetControlFont(lblTitle, FontBold(11F));
            lblTitle.Height = Math.Max(24, badge.Height);
            lblTitle.TextAlign = ContentAlignment.MiddleLeft;

            int contentW = cardW - padX * 2;
            var lblSub = MakeLabel("Chọn ảnh từ máy tính để làm ảnh đại diện hiển thị trên PocketLog.", padX, badge.Bottom + 10, 8.8F, FontStyle.Regular, clrTextMuted, contentW, lines: 2);

            Image previewImage = currentAvatarImage != null ? new Bitmap(currentAvatarImage) : null;
            string pendingAvatarBase64 = currentAvatarBase64 ?? "";
            bool hasUnsavedChange = false;
            string initialLetter = GetAvatarInitial(currentFullName);

            const int avtBoxSize = 104;
            var pnlAvatarPreview = new Panel
            {
                Size = new Size(avtBoxSize, avtBoxSize),
                Location = new Point((cardW - avtBoxSize) / 2, lblSub.Bottom + 14),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            pnlAvatarPreview.Paint += (s, e) =>
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var ringRect = new RectangleF(2f, 2f, avtBoxSize - 4f, avtBoxSize - 4f);
                using (var ringPen = new Pen(clrSoftGreenBorder, 2.5f))
                    g.DrawEllipse(ringPen, ringRect);

                var innerRect = new RectangleF(6f, 6f, avtBoxSize - 12f, avtBoxSize - 12f);
                Font f = GetCachedPaintFont(26F, FontStyle.Bold);
                PaintCircularAvatar(g, innerRect, previewImage, initialLetter, clrPrimaryGreen, f);
            };

            int pickW = Math.Max(156, MeasurePillBtnWidth("Chọn ảnh từ máy...", 8.8F, 14, true, 15));
            int clearW = Math.Max(104, MeasurePillBtnWidth("Xóa ảnh", 8.8F, 14));
            if (pickW + 8 + clearW > contentW)
            {
                clearW = Math.Clamp(clearW, 88, Math.Max(88, contentW / 3));
                pickW = Math.Max(120, contentW - 8 - clearW);
            }
            int totalActW = pickW + 8 + clearW;
            int actStartX = padX + Math.Max(0, (contentW - totalActW) / 2);
            int actY = pnlAvatarPreview.Bottom + 14;

            var btnPick = MakeBtn("Chọn ảnh từ máy...", actStartX, actY, pickW, 38, 14, clrSoftGreenBg, accentText, clrSoftGreenBorder, 1, 8.8F);
            btnPick.HoverState.FillColor = clrPrimaryGreen;
            btnPick.HoverState.ForeColor = Color.White;
            AttachBtnIcon(btnPick, UiIcon.Upload, accentText, 15);
            AttachControlImageDisposal(btnPick);

            var btnReset = MakeBtn("Xóa ảnh", btnPick.Right + 8, actY, clearW, 38, 14, clrInputBg, clrRedDanger, clrBorderLight, 1, 8.8F);
            btnReset.HoverState.FillColor = clrSoftRedBg;
            btnReset.Enabled = !string.IsNullOrEmpty(pendingAvatarBase64);

            var lblStatus = MakeLabel("", padX, actY + 46, 8.4F, FontStyle.Regular, clrRedDanger, contentW, lines: 2);
            lblStatus.Visible = false;

            int btnY = lblStatus.Bottom + 8;
            int saveBtnW = Math.Max(118, MeasurePillBtnWidth("Lưu avatar", 9.0F, 14));
            int cancelBtnW = Math.Max(88, MeasurePillBtnWidth("Hủy", 9.0F, 14));

            var btnSave = MakeBtn("Lưu avatar", cardW - padX - saveBtnW, btnY, saveBtnW, 40, 14, clrPrimaryGreen, Color.White, clrPrimaryGreen, 0, 9.0F);
            var btnCancel = MakeBtn("Hủy", btnSave.Left - 10 - cancelBtnW, btnY, cancelBtnW, 40, 14, clrInputBg, clrTextMain, clrBorderLight, 1, 9.0F);
            btnCancel.HoverState.FillColor = clrBorderLight;

            int cardH = btnSave.Bottom + 22;
            modal.ClientSize = new Size(cardW, cardH);
            modal.Location = new Point(
                this.Left + Math.Max(0, (this.Width - cardW) / 2),
                this.Top + Math.Max(0, (this.Height - cardH) / 2));

            card.Controls.AddRange(new Control[] { badge, lblTitle, lblSub, pnlAvatarPreview, btnPick, btnReset, lblStatus, btnCancel, btnSave });

            void PickAvatarFromFile()
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "Chọn ảnh đại diện",
                    Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif"
                };
                if (ofd.ShowDialog(modal) != DialogResult.OK) return;

                try
                {
                    using Image loaded = Image.FromFile(ofd.FileName);
                    string b64 = EncodeSquareAvatarBase64(loaded, 200);
                    Bitmap decoded = DecodeBase64Bitmap(b64);
                    if (string.IsNullOrEmpty(b64) || decoded == null)
                    {
                        decoded?.Dispose();
                        lblStatus.Text = "Không thể đọc tệp ảnh này! Vui lòng chọn ảnh khác.";
                        lblStatus.Visible = true;
                        return;
                    }

                    previewImage?.Dispose();
                    previewImage = decoded;
                    pendingAvatarBase64 = b64;
                    hasUnsavedChange = true;
                    btnReset.Enabled = true;
                    lblStatus.Visible = false;
                    pnlAvatarPreview.Invalidate();
                }
                catch
                {
                    lblStatus.Text = "Không thể mở tệp ảnh đã chọn!";
                    lblStatus.Visible = true;
                }
            }

            pnlAvatarPreview.Click += (s, e) => PickAvatarFromFile();
            btnPick.Click += (s, e) => PickAvatarFromFile();
            btnReset.Click += (s, e) =>
            {
                previewImage?.Dispose();
                previewImage = null;
                pendingAvatarBase64 = "";
                hasUnsavedChange = true;
                btnReset.Enabled = false;
                lblStatus.Visible = false;
                pnlAvatarPreview.Invalidate();
            };

            bool isSubmitting = false;
            btnCancel.Click += (s, e) =>
            {
                if (isSubmitting) return;
                modal.DialogResult = DialogResult.Cancel;
                modal.Close();
            };
            btnSave.Click += async (s, e) =>
            {
                if (isSubmitting || modal.IsDisposed) return;
                if (!hasUnsavedChange)
                {
                    modal.DialogResult = DialogResult.OK;
                    modal.Close();
                    return;
                }

                isSubmitting = true;
                btnSave.Enabled = false;
                btnCancel.Enabled = false;
                btnPick.Enabled = false;
                btnReset.Enabled = false;
                btnSave.Text = "Đang lưu...";
                lblStatus.Visible = false;

                var res = await SendProfileUpdateAndWaitAsync(new UpdateProfileRequestDto
                {
                    UpdateAvatar = true,
                    NewAvatarBase64 = pendingAvatarBase64
                });
                if (modal.IsDisposed) return;

                if (res.Success)
                {
                    modal.DialogResult = DialogResult.OK;
                    modal.Close();
                    return;
                }

                lblStatus.Text = string.IsNullOrWhiteSpace(res.Message) ? "Không thể cập nhật avatar!" : res.Message;
                lblStatus.Visible = true;
                btnSave.Text = "Lưu avatar";
                btnSave.Enabled = true;
                btnCancel.Enabled = true;
                btnPick.Enabled = true;
                btnReset.Enabled = !string.IsNullOrEmpty(pendingAvatarBase64);
                isSubmitting = false;
            };
            modal.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && !isSubmitting)
                {
                    e.Handled = true;
                    modal.DialogResult = DialogResult.Cancel;
                    modal.Close();
                }
            };
            modal.FormClosed += (s, e) =>
            {
                try { previewImage?.Dispose(); } catch { }
                previewImage = null;
            };

            modal.ShowDialog(this);
            modalBorderless.Dispose();
        }

        private static string EncodeSquareAvatarBase64(Image src, int targetSize = 200)
        {
            if (src == null) return "";
            try
            {
                int side = Math.Min(src.Width, src.Height);
                if (side <= 0) return "";
                int srcX = (src.Width - side) / 2;
                int srcY = (src.Height - side) / 2;

                using var square = new Bitmap(targetSize, targetSize);
                using (Graphics g = Graphics.FromImage(square))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, targetSize, targetSize), new Rectangle(srcX, srcY, side, side), GraphicsUnit.Pixel);
                }

                using var ms = new MemoryStream();
                ImageCodecInfo jpegCodec = null;
                foreach (var codec in ImageCodecInfo.GetImageEncoders())
                {
                    if (codec.FormatID == ImageFormat.Jpeg.Guid)
                    {
                        jpegCodec = codec;
                        break;
                    }
                }
                if (jpegCodec != null)
                {
                    using var encParams = new EncoderParameters(1);
                    encParams.Param[0] = new EncoderParameter(Encoder.Quality, 86L);
                    square.Save(ms, jpegCodec, encParams);
                }
                else
                {
                    square.Save(ms, ImageFormat.Jpeg);
                }
                return Convert.ToBase64String(ms.ToArray());
            }
            catch
            {
                return "";
            }
        }
    }
}

