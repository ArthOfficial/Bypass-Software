using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed partial class ChatGptDialog : Form
    {
        private static readonly Image ChatGptMark = LoadChatGptMark();
        private readonly ChatGptPlan plan;
        private readonly Func<string, CodexAccess> openCodexProfile;
        private CodexAccess codex;
        private string codexProfileId;
        private ShareSession session;
        private Rectangle captureArea;
        private Screenshot lastAttachedScreenshot;
        private readonly Func<string, bool> notify;
        private readonly Label account = Theme.Label("", Theme.Heading, Theme.Text);
        private readonly Label accountIdentity = Theme.Label("", Theme.Small, Theme.Muted);
        private readonly Label connectionBadge = Theme.Label("", Theme.SmallBold, Theme.Muted);
        private readonly Label connectionNotice = Theme.Label("", Theme.Body, Theme.Muted);
        private readonly Label quota = Theme.Label("", Theme.Small, Theme.Muted);
        private readonly Label status = Theme.Label("", Theme.Small, Theme.Muted);
        private readonly Button connect = Theme.Button("Continue with ChatGPT");
        private readonly Button addAccount = Theme.Button("Add account");
        private readonly Button disconnect = Theme.Button("Sign out");
        private readonly Button cancelSignIn = Theme.Button("Cancel sign-in");
        private readonly Button refreshModels = Theme.Button("Refresh models");
        private readonly Button ask = IconButton("\uE724", "Send message", true);
        private readonly Button usage = Theme.Button("Manage usage");
        private readonly Button capture = IconButton("\uE722", "Attach a screenshot");
        private readonly Button choose = IconButton("\uE723", "Attach images");
        private readonly ChatPicker accounts = new ChatPicker("Switch account");
        private readonly ChatPicker provider = new ChatPicker("ChatGPT connection method");
        private readonly ChatPicker models = new ChatPicker("Model");
        private readonly TextBox composer = new TextBox();
        private readonly ChatTranscript transcript = new ChatTranscript();
        private readonly List<ChatMessage> history = new List<ChatMessage>();
        private readonly List<ChatImage> attachments = new List<ChatImage>();
        private readonly Dictionary<string, string> resetAttempts = new Dictionary<string, string>();
        private readonly Action<string> trace;
        private CancellationTokenSource pending;
        private bool signingIn;
        private bool needsSignIn;
        private bool signInFailed;
        private CodexAccess.Account codexAccount;
        private int? fiveHourRemaining;
        private int? availableResets;
        private ChatGptPlan.SignInStage signInStage;
        private string instructions;
        private bool notifyReplies;
        private bool sending;
        private bool initialized;
        private bool keepAccountsOpen;
        private AlertPopup chatAlert;
        private ChatMessage currentMessage;
        private string currentReply = "";

        public ChatGptDialog(ShareSession session, Rectangle captureArea, Func<string, bool> notify, Action<string> trace)
            : this(session, captureArea, notify, new ChatGptPlan(), trace) { }

        internal ChatGptDialog(ShareSession session, Rectangle captureArea, Func<string, bool> notify, ChatGptPlan plan,
            Action<string> trace = null, Func<string, CodexAccess> openCodexProfile = null)
        {
            this.plan = plan;
            this.session = session;
            this.captureArea = captureArea;
            this.notify = notify;
            this.trace = trace ?? delegate { };
            this.openCodexProfile = openCodexProfile ?? (id => new CodexAccess(id));
            codexProfileId = ChatPreferences.ActiveCodexProfile;
            codex = this.openCodexProfile(codexProfileId);
            instructions = ChatPreferences.Instructions;
            notifyReplies = ChatPreferences.Notify;
            BuildLayout();

            models.SelectedIndexChanged += (sender, args) => RefreshControls();
            composer.TextChanged += (sender, args) => { UpdateComposerPrompt(); RefreshControls(); };
            status.TextChanged += (sender, args) => RefreshChatAlert();
            provider.SelectionChangeCommitted += (sender, args) => Run(LoadAccount);
            capture.Click += (sender, args) => Run(CaptureScreen);
            choose.Click += ChooseImage;
            accounts.SelectionChangeCommitted += (sender, args) => SwitchAccount(accounts.SelectedItem as AccountOption);
            connect.Click += (sender, args) => BeginSignIn(false);
            addAccount.Click += (sender, args) => BeginSignIn(true);
            cancelSignIn.Click += (sender, args) => { if (signingIn && pending != null) pending.Cancel(); };
            refreshModels.Click += (sender, args) => Run(RefreshAccount);
            disconnect.Click += (sender, args) => Run(async cancellation =>
            {
                SetConnectionNotice("Signing out…", Theme.Muted, false);
                bool revoked = true;
                if (UsingCodex)
                {
                    await codex.SignOut(cancellation);
                    codexAccount = null;
                    SetCodexUsage(null);
                }
                else revoked = await plan.SignOut(cancellation);
                cancellation.ThrowIfCancellationRequested();
                needsSignIn = false;
                signInFailed = false;
                models.Clear();
                ClearChat();
                SetAccountPanel(true);
                status.Text = "";
                ShowAccounts();
                SetConnectionNotice(revoked ? "Signed out of this account." : "Signed out on this PC. Check ChatGPT settings to confirm remote access was revoked.",
                    revoked ? Theme.Muted : Theme.StopText);
            });
            ask.Click += (sender, args) => { if (sending) pending.Cancel(); else Run(SendChat); };
            Shown += (sender, args) => InitializeChat();
            ShowAccounts();
            SetConnectionNotice(AccountHelp(), Theme.Muted, false);
            RenderAttachments();
            RefreshControls();
        }

        private bool UsingCodex { get { return provider.SelectedIndex == 0; } }
        private bool Connected { get { return UsingCodex ? codexAccount != null : plan.Connected; } }
        private bool CanSendMessage { get { return Connected && !needsSignIn && models.SelectedItem != null; } }

        private void InitializeChat()
        {
            if (initialized) return;
            initialized = true;
            Run(async token =>
            {
                await LoadAccount(token);
                if (!IsDisposed && models.ItemCount > 0 && !keepAccountsOpen) SetAccountPanel(false);
            });
        }

        public void UpdateCaptureContext(ShareSession current, Rectangle area, bool attachLatest = false)
        {
            if (!ReferenceEquals(session, current)) lastAttachedScreenshot = null;
            session = current;
            captureArea = area;
            if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.SetDisplays(DisplayChoice.Available(), captureArea);
            if (Sharing && signingIn && pending != null) pending.Cancel();
            ShowAccounts();
            RefreshControls();
            var screenshot = attachLatest && session != null ? session.LatestScreenshot : null;
            if (screenshot == null || ReferenceEquals(lastAttachedScreenshot, screenshot)) return;
            lastAttachedScreenshot = screenshot;
            attachments.Add(new ChatImage("Screenshot " + screenshot.Number, screenshot.Frame.Bytes, "image/jpeg"));
            RenderAttachments();
        }

        public void PresentChat(bool manageAccounts = false)
        {
            if (manageAccounts)
            {
                keepAccountsOpen = true;
                SetAccountPanel(true);
            }
            if (Owner != null)
            {
                if (!Owner.Visible) Owner.Show();
                if (Owner.WindowState == FormWindowState.Minimized) Owner.WindowState = FormWindowState.Normal;
            }
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public event EventHandler ChatAlertStateChanged;

        public Rectangle ChatAlertBounds
        {
            get { return chatAlert != null && chatAlert.Visible ? chatAlert.Bounds : Rectangle.Empty; }
        }

        public bool IsChatAlertVisible
        {
            get { return chatAlert != null && !chatAlert.IsDisposed && chatAlert.Visible; }
        }

        public bool DismissVisibleChatAlert()
        {
            if (chatAlert == null || chatAlert.IsDisposed || !chatAlert.Visible) return false;
            chatAlert.Dismiss();
            return true;
        }

        public void PresentChatAlert()
        {
            if (chatAlert == null || chatAlert.IsDisposed)
            {
                chatAlert = new AlertPopup(
                    (text, photos) =>
                    {
                        if (CanSendMessage) Run(token => SendMessage(text, photos, true, token));
                    },
                    () => { if (sending && pending != null) pending.Cancel(); },
                    () => PresentChat(true),
                    SwitchAccount,
                    display => Run(token => CaptureAlertDisplay(display, token)),
                    photo => PreviewImage(photo, chatAlert, new Size(650, 420)),
                    () => OpenSettings(chatAlert),
                    ConfirmCodexReset);
                chatAlert.SetAccounts(accounts.Items, accounts.SelectedIndex);
                chatAlert.FormClosing += (sender, args) =>
                {
                    if (args.CloseReason == CloseReason.WindowsShutDown ||
                        args.CloseReason == CloseReason.ApplicationExitCall ||
                        args.CloseReason == CloseReason.FormOwnerClosing) return;
                    args.Cancel = true;
                    if (args.CloseReason == CloseReason.UserClosing) chatAlert.Dismiss();
                };
                chatAlert.VisibleChanged += (sender, args) =>
                {
                    if (ChatAlertStateChanged != null) ChatAlertStateChanged(this, EventArgs.Empty);
                };
                SyncAlertHistory();
            }
            if (chatAlert.Visible && !chatAlert.CanFocus) return;
            chatAlert.SetDisplays(DisplayChoice.Available(), captureArea);
            InitializeChat();
            RefreshChatAlert();
            chatAlert.PresentChat();
            if (ChatAlertStateChanged != null) ChatAlertStateChanged(this, EventArgs.Empty);
        }

        private void SyncAlertHistory()
        {
            if (chatAlert == null || chatAlert.IsDisposed) return;
            chatAlert.SetChatHistory(history);
            if (currentMessage == null) return;
            chatAlert.BeginChatReply(currentMessage);
            if (currentReply.Length > 0) chatAlert.SetChatReply(currentReply);
        }

        private void RefreshChatAlert()
        {
            if (chatAlert == null || chatAlert.IsDisposed) return;
            bool canSend = CanSendMessage;
            string context = canSend ? models.SelectedItem.ToString() : UsingCodex ? "Codex account" : "Direct plan access";
            string current = status.Text;
            if (String.IsNullOrEmpty(current))
                current = pending != null ? (sending ? "Waiting for ChatGPT…" : "Updating account…") :
                    canSend ? "Enter to send · Ctrl+V to paste an image" : "Open Accounts to connect and choose a model.";
            chatAlert.SetChatState(context, current, canSend, pending != null, sending);
            bool showUsage = UsingCodex && Connected && !needsSignIn;
            chatAlert.SetUsage(showUsage ? fiveHourRemaining : null, showUsage ? availableResets : null);
        }

        private void SetCodexUsage(CodexAccess.UsageSnapshot usage)
        {
            fiveHourRemaining = usage == null ? null : usage.FiveHourRemaining;
            availableResets = usage == null ? null : usage.AvailableResets;
            quota.Text = usage == null ? "" : FormatPlan(codexAccount) + "  ·  " + usage.Summary;
            RefreshChatAlert();
        }

        private void SwitchAccount(AccountOption picked)
        {
            if (picked == null || picked.ClientId == (UsingCodex ? codexProfileId : plan.ActiveClientId)) return;
            Run(async cancellation =>
            {
                try
                {
                    if (UsingCodex)
                    {
                        var selected = this.openCodexProfile(picked.ClientId);
                        ChatPreferences.ActiveCodexProfile = picked.ClientId;
                        codexProfileId = picked.ClientId;
                        codex = selected;
                        codexAccount = null;
                        await LoadAccount(cancellation);
                        return;
                    }
                    await plan.Select(picked.ClientId, cancellation);
                    needsSignIn = false;
                    signInFailed = false;
                    models.Clear();
                    ClearChat();
                    ShowAccounts();
                    if (plan.Connected) await LoadModels(cancellation);
                    else SetConnectionNotice(AccountHelp(), Theme.Muted, false);
                }
                catch
                {
                    if (!IsDisposed) ShowAccounts();
                    throw;
                }
            });
        }

        private void ConfirmCodexReset()
        {
            if (pending != null || !UsingCodex || !Connected || needsSignIn || availableResets.GetValueOrDefault() <= 0) return;
            string email = codexAccount.Email;
            string profile = codexProfileId + ":" + email;
            string attemptKey;
            bool retry = resetAttempts.TryGetValue(profile, out attemptKey);
            string confirmation = retry ? "Retry the pending reset for the active Codex account?" :
                "Use one banked reset for the active Codex account? OpenAI will apply it to eligible usage limits.";
            if (MessageBox.Show(chatAlert, confirmation, "Codex usage reset", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!retry) resetAttempts[profile] = attemptKey = Guid.NewGuid().ToString();
            Run(async cancellation =>
            {
                status.Text = "Checking the Codex reset…";
                var result = await codex.RedeemReset(email, attemptKey, cancellation);
                string outcome = result.Item1;
                if (outcome != "reset" && outcome != "alreadyRedeemed" && outcome != "nothingToReset" && outcome != "noCredit")
                    throw new InvalidOperationException("Codex could not confirm the reset. Try again to check the same reset.");
                resetAttempts.Remove(profile);
                if (IsDisposed) return;
                SetCodexUsage(result.Item2);
                status.Text = outcome == "reset" || outcome == "alreadyRedeemed" ? "Codex reset applied." :
                    outcome == "nothingToReset" ? "Codex says no usage window is eligible for a reset yet." : "No banked reset is available.";
            });
        }

        private async Task LoadAccount(CancellationToken cancellation)
        {
            needsSignIn = false;
            signInFailed = false;
            SetCodexUsage(null);
            models.Clear();
            status.Text = "";
            ClearChat();
            if (UsingCodex)
            {
                SetConnectionNotice("Checking your Codex account…", Theme.Muted, false);
                try
                {
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                    {
                        deadline.CancelAfter(TimeSpan.FromSeconds(18));
                        codexAccount = await codex.ReadAccount(deadline.Token);
                        ChatPreferences.RememberAccount(codexProfileId, codexAccount);
                    }
                }
                catch (Exception error)
                {
                    cancellation.ThrowIfCancellationRequested();
                    codexAccount = null;
                    SetConnectionNotice(ChatGptPlan.ConnectionError(error), Theme.StopText, false);
                    ShowAccounts();
                    return;
                }
            }
            ShowAccounts();
            if (Connected) await LoadModels(cancellation);
            else SetConnectionNotice(AccountHelp(), Theme.Muted, false);
        }

        private async Task RefreshAccount(CancellationToken cancellation)
        {
            if (UsingCodex)
            {
                var previous = codexAccount;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(18));
                    codexAccount = await codex.ReadAccount(deadline.Token);
                }
                if (!String.Equals(previous == null ? null : previous.Email, codexAccount == null ? null : codexAccount.Email,
                    StringComparison.OrdinalIgnoreCase)) ClearChat();
                ChatPreferences.RememberAccount(codexProfileId, codexAccount);
            }
            ShowAccounts();
            if (Connected) await LoadModels(cancellation);
            else
            {
                models.Clear();
                SetCodexUsage(null);
                SetAccountPanel(true);
                SetConnectionNotice(AccountHelp(), Theme.Muted, false);
            }
        }

        private static Image LoadChatGptMark()
        {
            // Official white mark from developers.openai.com/assets/siwc/chatgpt-logo-white.svg.
            using (var stream = typeof(ChatGptDialog).Assembly.GetManifestResourceStream("BypassSoftware.ChatGptMark.png"))
            using (var original = Image.FromStream(stream))
                return new Bitmap(original, 21, 21);
        }

        private void BeginSignIn(bool newAccount)
        {
            Run(async cancellation =>
            {
                signingIn = true;
                signInFailed = false;
                signInStage = ChatGptPlan.SignInStage.Starting;
                if (UsingCodex) SetConnectionNotice("Starting Codex browser sign-in…", Theme.Muted, false);
                RefreshControls();
                try
                {
                    if (UsingCodex)
                    {
                        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                        {
                            deadline.CancelAfter(TimeSpan.FromMinutes(5));
                            try
                            {
                                string profileId = newAccount ? Guid.NewGuid().ToString("N") : codexProfileId;
                                var selected = newAccount ? openCodexProfile(profileId) : codex;
                                var verified = await selected.SignIn(
                                    () => ShowSignInStage(ChatGptPlan.SignInStage.WaitingForBrowser, newAccount), deadline.Token);
                                ChatPreferences.RememberAccount(profileId, verified);
                                ChatPreferences.ActiveCodexProfile = profileId;
                                codex = selected;
                                codexProfileId = profileId;
                                codexAccount = verified;
                            }
                            catch (OperationCanceledException)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                throw new InvalidOperationException("Codex sign-in timed out. You can start again from Bypass Software.");
                            }
                        }
                    }
                    else await plan.Connect(newAccount, stage => ShowSignInStage(stage, newAccount), cancellation);
                }
                catch (OperationCanceledException)
                {
                    if (!IsDisposed) SetConnectionNotice("Sign-in canceled. You can start again here.", Theme.Muted);
                    return;
                }
                catch (Exception error)
                {
                    signInFailed = true;
                    if (!IsDisposed) SetConnectionNotice(ChatGptPlan.ConnectionError(error), Theme.StopText);
                    return;
                }
                finally
                {
                    signingIn = false;
                    if (!IsDisposed)
                    {
                        ShowAccounts();
                        RefreshControls();
                    }
                }
                if (IsDisposed || cancellation.IsCancellationRequested) return;
                needsSignIn = false;
                models.Clear();
                SetCodexUsage(null);
                ClearChat();
                status.Text = "";
                SetConnectionNotice(Connected ? "Account connected." : "Account verified. Allow plan usage to load your models.", Theme.Accent);
                RefreshControls();
                if (Connected)
                {
                    await LoadModels(cancellation);
                    if (!IsDisposed && models.ItemCount > 0) SetAccountPanel(false);
                }
            });
        }

        private void ShowSignInStage(ChatGptPlan.SignInStage stage, bool newAccount)
        {
            if (IsDisposed) return;
            signInStage = stage;
            string message;
            switch (stage)
            {
                case ChatGptPlan.SignInStage.WaitingForBrowser:
                    message = newAccount ? "Choose the account to add in your browser. Your existing accounts stay signed in." :
                        "Finish sign-in in your browser, then return to Bypass Software.";
                    break;
                case ChatGptPlan.SignInStage.ExchangingCode:
                    message = "The browser returned. Completing sign-in with OpenAI…";
                    break;
                case ChatGptPlan.SignInStage.VerifyingAccount:
                    message = "Verifying and saving your ChatGPT account…";
                    break;
                default:
                    message = "Checking OpenAI sign-in settings…";
                    break;
            }
            SetConnectionNotice(message, Theme.Muted);
            connectionBadge.Text = SignInProgress();
        }

        private void SetConnectionNotice(string message, Color color, bool writeLog = true)
        {
            connectionNotice.Text = message;
            connectionNotice.ForeColor = color;
            if (writeLog) trace(message);
        }

        private string AccountHelp()
        {
            if (Sharing) return "Stop sharing before signing in.";
            if (UsingCodex) return "Sign in through Codex to see the models and limits for your ChatGPT account.";
            if (plan.SignedIn) return "Allow plan usage to load the models available to this account.";
            return "Use your ChatGPT plan for eligible chat requests in Bypass Software.";
        }

        private void ShowAccounts()
        {
            accounts.Clear();
            if (UsingCodex)
            {
                var profiles = ChatPreferences.CodexAccounts();
                if (!profiles.ContainsKey(codexProfileId)) profiles.Add(codexProfileId, "");
                int number = 0;
                foreach (var profile in profiles.OrderBy(item => item.Key.Length > 0).ThenBy(item => item.Value, StringComparer.CurrentCultureIgnoreCase))
                {
                    number++;
                    string email = Sharing ? "" : profile.Value;
                    string state = profile.Key == codexProfileId && codexAccount == null ? " (signed out)" : "";
                    int index = accounts.Add(new AccountOption(profile.Key, number, email, state));
                    if (profile.Key == codexProfileId) accounts.SelectedIndex = index;
                }
                if (codexAccount == null) accountIdentity.Text = "No Codex account connected";
                else
                {
                    string label = FormatPlan(codexAccount);
                    accountIdentity.Text = Sharing || String.IsNullOrEmpty(codexAccount.Email) ? label : label + "  ·  " + codexAccount.Email;
                }
            }
            else
            {
                for (int i = 0; i < plan.Accounts.Length; i++)
                {
                    var profile = plan.Accounts[i];
                    string email = Sharing ? "" : profile.Email;
                    string state = profile.SignedIn ? "" : String.IsNullOrEmpty(profile.Subject) ? " (finish setup)" : " (signed out)";
                    int index = accounts.Add(new AccountOption(profile.ClientId, i + 1, email, state));
                    if (profile.ClientId == plan.ActiveClientId) accounts.SelectedIndex = index;
                }
                accountIdentity.Text = accounts.SelectedItem == null ? "No saved account" : accounts.SelectedItem.ToString();
            }
            if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.SetAccounts(accounts.Items, accounts.SelectedIndex);
        }

        private bool Sharing { get { return session != null && session.EndReason == null; } }

        private async Task CaptureScreen(CancellationToken cancellation)
        {
            byte[] bytes = await CapturePixels(this, captureArea, cancellation);
            attachments.Add(new ChatImage("Screenshot", bytes, "image/jpeg"));
            RenderAttachments();
            status.Text = "";
        }

        private async Task CaptureAlertDisplay(DisplayChoice display, CancellationToken cancellation)
        {
            status.Text = "Capturing " + display.Title + "…";
            byte[] bytes = await CapturePixels(chatAlert, display.Area, cancellation);
            if (chatAlert == null || chatAlert.IsDisposed) return;
            chatAlert.AddAttachment(new ChatImage(display.Title + " screenshot", bytes, "image/jpeg"));
            status.Text = "";
        }

        private static async Task<byte[]> CapturePixels(Form surface, Rectangle area, CancellationToken cancellation)
        {
            double previous = surface.Opacity;
            surface.Opacity = 0;
            try
            {
                await Task.Delay(200, cancellation);
                byte[] bytes = await Task.Run(() =>
                {
                    using (var screen = new ScreenCapture(area)) return screen.NextFrame();
                }, cancellation);
                cancellation.ThrowIfCancellationRequested();
                return bytes;
            }
            finally { if (!surface.IsDisposed) surface.Opacity = previous; }
        }

        private void ChooseImage(object sender, EventArgs args)
        {
            using (var picker = new OpenFileDialog
            {
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
                CheckFileExists = true, Multiselect = true
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string[] paths = picker.FileNames;
                Run(async cancellation =>
                {
                    var selected = new List<ChatImage>();
                    int unreadable = 0;
                    foreach (string path in paths)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        try { selected.Add(await Task.Run(() => ChatImage.Load(path), cancellation)); }
                        catch (IOException) { unreadable++; }
                        catch (UnauthorizedAccessException) { unreadable++; }
                        catch (ArgumentException) { unreadable++; }
                        catch (System.Runtime.InteropServices.ExternalException) { unreadable++; }
                        catch (OutOfMemoryException) { unreadable++; } // GDI+ also uses this for unsupported files.
                    }
                    cancellation.ThrowIfCancellationRequested();
                    attachments.AddRange(selected);
                    RenderAttachments();
                    status.Text = unreadable == 0 ? "" : unreadable + (unreadable == 1 ? " image could not be opened." : " images could not be opened.");
                });
            }
        }

        private void ClearChat(bool clearDraft = false)
        {
            history.Clear();
            transcript.ClearMessages();
            SyncAlertHistory();
            if (clearDraft && chatAlert != null && !chatAlert.IsDisposed)
            {
                chatAlert.SetDraft("");
                chatAlert.ClearAttachments();
            }
            if (!clearDraft) return;
            composer.Clear();
            attachments.Clear();
            RenderAttachments();
        }

        private Task SendChat(CancellationToken cancellation)
        {
            return SendMessage(composer.Text, attachments.ToArray(), false, cancellation);
        }

        private async Task SendMessage(string draft, ChatImage[] photos, bool fromAlert, CancellationToken cancellation)
        {
            string text = draft.Trim();
            if (text.Length == 0 && photos.Length == 0) return;
            var model = models.SelectedItem as ChatGptPlan.Model;
            if (!Connected || needsSignIn || model == null)
            {
                status.Text = "Connect ChatGPT and choose a model to send this message.";
                return;
            }
            if (!model.SupportsImages && photos.Length > 0)
                throw new InvalidOperationException("Choose an image-capable model before sending, or remove the attachments.");

            var message = new ChatMessage(false, text, photos);
            var userRow = transcript.Add(message, PreviewImage);
            if (fromAlert)
            {
                chatAlert.SetDraft("");
                chatAlert.ClearAttachments();
            }
            else
            {
                composer.Clear();
                attachments.Clear();
                RenderAttachments();
            }
            // Keep the text conversation and send image bytes only with the turn that attached them.
            var conversation = history.Select(item => item.Images.Length == 0 ? item :
                new ChatMessage(item.Assistant, item.Text.Length == 0 ? "[Image attached in an earlier turn]" : item.Text))
                .Concat(new[] { message }).ToArray();
            var replyRow = transcript.Add(new ChatMessage(true, "Thinking…"), PreviewImage);
            var rendered = new StringBuilder();
            bool changed = false;
            string completedReply = null;
            try
            {
                sending = true;
                currentMessage = message;
                status.Text = "Waiting for ChatGPT…";
                if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.BeginChatReply(message);
                RefreshControls();
                using (var update = new System.Windows.Forms.Timer { Interval = 80 })
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(5));
                    update.Tick += (sender, args) =>
                    {
                        if (!changed || IsDisposed) return;
                        changed = false;
                        bool follow = transcript.AtEnd;
                        currentReply = rendered.ToString();
                        replyRow.SetText(currentReply);
                        if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.SetChatReply(currentReply);
                        if (follow) transcript.ScrollToEnd();
                    };
                    Action<string> onDelta = delta => { rendered.Append(delta); changed = true; };
                    update.Start();
                    string reply = UsingCodex
                        ? await codex.SendChat(model.Slug, instructions, conversation, onDelta, remaining =>
                        {
                            fiveHourRemaining = remaining;
                            RefreshChatAlert();
                        }, deadline.Token)
                        : await plan.SendChat(model.Slug, instructions, conversation, onDelta, deadline.Token);
                    deadline.Token.ThrowIfCancellationRequested();
                    update.Stop();
                    if (IsDisposed) return;
                    bool followReply = transcript.AtEnd;
                    replyRow.SetText(reply);
                    if (followReply) transcript.ScrollToEnd();
                    history.Add(message);
                    history.Add(new ChatMessage(true, reply));
                    if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.CompleteChatReply(reply);
                    status.Text = "";
                    completedReply = reply;
                }
            }
            catch
            {
                if (!IsDisposed)
                {
                    transcript.Remove(replyRow);
                    transcript.Remove(userRow);
                    if (chatAlert != null && !chatAlert.IsDisposed) chatAlert.RemovePendingChatReply();
                    if (fromAlert && chatAlert != null && !chatAlert.IsDisposed)
                        chatAlert.RestoreDraft(draft, photos);
                    if (!fromAlert)
                    {
                        composer.Text = draft;
                        attachments.AddRange(photos);
                        RenderAttachments();
                    }
                }
                throw;
            }
            finally
            {
                sending = false;
                currentMessage = null;
                currentReply = "";
                if (!IsDisposed) RefreshControls();
            }
            if (completedReply != null && notifyReplies && !notify(completedReply))
                status.Text = "Reply received. Windows did not accept the notification.";
        }

        private static string FormatPlan(CodexAccess.Account account)
        {
            return String.IsNullOrWhiteSpace(account.Plan) ? "ChatGPT account" :
                "ChatGPT " + System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(account.Plan.Replace('_', ' '));
        }

        private async void Run(Func<CancellationToken, Task> operation)
        {
            if (pending != null) return;
            using (var cancellation = new CancellationTokenSource())
            {
                pending = cancellation;
                RefreshControls();
                try { await operation(cancellation.Token); }
                catch (OperationCanceledException) { if (!IsDisposed) status.Text = "The request timed out or was canceled."; }
                catch (ChatGptPlan.ReconnectRequired error)
                {
                    if (!IsDisposed)
                    {
                        needsSignIn = true;
                        if (UsingCodex) codexAccount = null;
                        SetCodexUsage(null);
                        models.Clear();
                        ShowAccounts();
                        SetAccountPanel(true);
                        SetConnectionNotice(error.Message, Theme.StopText);
                    }
                }
                catch (InvalidOperationException error) { if (!IsDisposed) status.Text = error.Message; }
                catch (Exception) { if (!IsDisposed) status.Text = "The ChatGPT connection failed. Check your connection and try again."; }
                finally
                {
                    pending = null;
                    if (!IsDisposed) RefreshControls();
                }
            }
        }

        private async Task LoadModels(CancellationToken cancellation)
        {
            var previous = models.SelectedItem as ChatGptPlan.Model;
            SetCodexUsage(null);
            models.Clear();
            quota.Text = UsingCodex ? "Loading Codex usage…" : "";
            SetConnectionNotice("Connected. Loading the models available to this account…", Theme.Accent, false);
            ChatGptPlan.Model[] available = null;
            Exception loadError = null;
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(20));
                    if (UsingCodex)
                    {
                        var catalog = await codex.GetCatalog(deadline.Token);
                        if (IsDisposed) return;
                        if (codexAccount != null && !String.Equals(codexAccount.Email, catalog.Account.Email, StringComparison.OrdinalIgnoreCase))
                            ClearChat();
                        codexAccount = catalog.Account;
                        ShowAccounts();
                        available = catalog.Models;
                        SetCodexUsage(catalog.Usage);
                    }
                    else available = await plan.GetModels(deadline.Token);
                }
            }
            catch (ChatGptPlan.ReconnectRequired) { throw; }
            catch (Exception error) { loadError = error; }
            if (loadError != null)
            {
                cancellation.ThrowIfCancellationRequested();
                if (IsDisposed) return;
                quota.Text = "";
                string retry = UsingCodex ? "Use Refresh access to try again." : "Use Refresh models to try again.";
                string reason = loadError is OperationCanceledException ? "The request timed out. " + retry :
                    loadError is InvalidOperationException ? loadError.Message : retry;
                SetConnectionNotice("Connected. Models could not load. " + reason, Theme.StopText);
                SetAccountPanel(true);
                if (UsingCodex && Connected)
                {
                    try
                    {
                        var usage = await codex.GetUsage(codexAccount.Email, cancellation);
                        if (!IsDisposed) SetCodexUsage(usage);
                    }
                    catch (InvalidOperationException) { }
                    catch (OperationCanceledException) { cancellation.ThrowIfCancellationRequested(); }
                }
                return;
            }
            cancellation.ThrowIfCancellationRequested();
            models.AddRange(available);
            if (models.ItemCount > 0)
            {
                int index = previous == null ? -1 : Array.FindIndex(available, model => model.Slug == previous.Slug);
                if (index < 0) index = Array.FindIndex(available, model => model.IsDefault);
                models.SelectedIndex = Math.Max(index, 0);
            }
            SetConnectionNotice(models.ItemCount > 0 ? "Connected. Your models are ready." :
                "Connected. OpenAI returned no models for this account.", Theme.Accent);
            if (models.ItemCount == 0) SetAccountPanel(true);
        }

        private void RefreshControls()
        {
            bool connected = Connected && !needsSignIn;
            bool signedIn = UsingCodex ? codexAccount != null : plan.SignedIn;
            bool idle = pending == null;
            account.Text = UsingCodex ? "ChatGPT via Codex" : connected ? "Using your ChatGPT plan" : "Use your ChatGPT plan";
            connectionBadge.Text = signingIn ? SignInProgress() : connected ? "Connected" : needsSignIn ? "Sign-in required" :
                signedIn ? "Permission needed" : signInFailed ? "Sign-in failed" : "Signed out";
            connectionBadge.BackColor = connected && !signingIn ? Theme.LiveBackground : Theme.Secondary;
            connectionBadge.ForeColor = connected && !signingIn ? Theme.LiveText : signInFailed ? Theme.StopText : Theme.Muted;
            connect.Text = needsSignIn ? "Reconnect" : signedIn ? "Enable plan usage" : signInFailed ? "Try sign-in again" : "Continue with ChatGPT";
            connect.Visible = !connected && !signingIn;
            connect.Enabled = idle && !Sharing;
            cancelSignIn.Visible = signingIn;
            provider.Enabled = idle;
            bool canSwitch = accounts.ItemCount > 1;
            accounts.Visible = canSwitch;
            accounts.Enabled = idle && canSwitch;
            accountIdentity.Visible = !canSwitch;
            addAccount.Visible = !signingIn;
            addAccount.Enabled = idle && !Sharing;
            disconnect.Visible = !signingIn && signedIn;
            usage.Visible = !signingIn && signedIn;
            usage.Enabled = idle && !Sharing;
            disconnect.Enabled = signedIn && idle;
            refreshModels.Enabled = idle && (connected || UsingCodex);
            refreshModels.Text = UsingCodex ? "Refresh access" : "Refresh models";
            bool hasModels = models.ItemCount > 0;
            models.Enabled = hasModels && connected && idle;
            models.Placeholder = connected ? "No models loaded" : "Select an account to load models";
            models.UpdateLabel();
            accountMenu.Text = signedIn || canSwitch ? "Accounts" : "Sign in";
            capture.Enabled = choose.Enabled = composer.Enabled = draftImages.Enabled = gear.Enabled = newChat.Enabled = idle;
            bool hasText = !String.IsNullOrWhiteSpace(composer.Text);
            bool hasImages = attachments.Count > 0;
            ask.Enabled = sending || (idle && ((connected && hasModels && (hasText || hasImages)) || (hasImages && !hasText)));
            ask.Text = sending ? "\uE71A" : "\uE724";
            ask.AccessibleName = sending ? "Stop response" : "Send message";
            RefreshChatAlert();
        }

        private string SignInProgress()
        {
            switch (signInStage)
            {
                case ChatGptPlan.SignInStage.Starting: return "Starting sign-in";
                case ChatGptPlan.SignInStage.WaitingForBrowser: return "Waiting for browser";
                default: return "Completing sign-in";
            }
        }

        internal sealed class AccountOption
        {
            public readonly string ClientId;
            public readonly string AlertLabel;
            private readonly string label;
            public AccountOption(string id, int number, string email, string state)
            {
                ClientId = id;
                string account = "Account " + number;
                label = account + (String.IsNullOrEmpty(email) ? "" : " · " + email) + state;
                AlertLabel = (String.IsNullOrEmpty(email) ? account : email) + state;
            }
            public override string ToString() { return label; }
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            base.OnFormClosing(args);
            if (!args.Cancel && args.CloseReason != CloseReason.FormOwnerClosing && pending != null) pending.Cancel();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pending != null) pending.Cancel();
                if (chatAlert != null) chatAlert.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
