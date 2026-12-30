namespace Loupedeck.T3CodePlugin
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    using Loupedeck.T3CodePlugin.T3;

    public class T3CodePlugin : Plugin
    {
        private const String TokenSetting = "t3-mcp-token";
        private const String ReadSetting = "thread-read-at";
        private const String NewThreadSetting = "new-thread-cell";
        private readonly UnreadList _unread;
        private readonly PluginPreferenceAccount _account;
        private CancellationTokenSource _signIn;
        private volatile Boolean _unloaded;

        public override Boolean UsesApplicationApiOnly => true;

        public override Boolean HasNoApplication => true;

        public ThreadMonitor Monitor { get; }

        public T3CodePlugin()
        {
            PluginLog.Init(this.Log);
            PluginResources.Init(this.Assembly);
            this.Monitor = new ThreadMonitor(SignIn.Origin, this.Token, m => PluginLog.Warning(m), this._unread = new UnreadList(json => this.SetPluginSetting(ReadSetting, json, false)));
            this._account = new PluginPreferenceAccount("t3-code")
            {
                DisplayName = "T3 Code",
                IsRequired = true,
                LoginUrlTitle = "Sign in",
                LogoutUrlTitle = "Sign out",
            };
            this.PluginPreferences.Add(this._account);
        }

        public override void Load()
        {
            this._account.LoginRequested += this.OnLogin;
            this._account.LogoutRequested += this.OnLogout;
            this.Monitor.SignedOut += this.ClearToken;
            this._unread.Load(this.TryGetPluginSetting(ReadSetting, out var read) ? read : null);
            this.Monitor.Start();
        }

        public override void Unload()
        {
            this._unloaded = true;
            this._account.LoginRequested -= this.OnLogin;
            this._account.LogoutRequested -= this.OnLogout;
            this.Monitor.SignedOut -= this.ClearToken;
            this._signIn?.Cancel();
            this.Monitor.Stop();
        }

        public void BeginSignIn()
        {
            // A new attempt replaces one whose browser tab was abandoned.
            this._signIn?.Cancel();
            var attempt = this._signIn = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            _ = Task.Run(async () =>
            {
                try
                {
                    await this.ShowCode(attempt.Token);
                    var token = await SignIn.Run(SignIn.Origin(), SignIn.Open, attempt.Token);
                    // Plugin settings are encrypted by the service. Never back this one up online.
                    this.SetPluginSetting(TokenSetting, token, false);
                    this._account.ReportLogin("T3 Code", "stored-in-settings", "");
                    this.OnPluginStatusChanged(Loupedeck.PluginStatus.Normal, "");
                    PluginLog.Info("Signed in to T3 Code");
                }
                catch (Exception ex)
                {
                    // A newer attempt owns the message now.
                    if (this._signIn != attempt || this._unloaded)
                    {
                        return;
                    }
                    if (attempt.IsCancellationRequested)
                    {
                        this.OnPluginStatusChanged(Loupedeck.PluginStatus.Warning, "The sign-in code expired. Click Sign in to get a new one.");
                        return;
                    }
                    PluginLog.Error(ex, "T3 Code sign-in failed");
                    this.OnPluginStatusChanged(Loupedeck.PluginStatus.Error, "T3 Code sign-in failed. Check that T3 Code is running, then click Sign in again.");
                }
            });
        }

        private async Task ShowCode(CancellationToken ct)
        {
            String code;
            try
            {
                code = await ApprovalCode.Create(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                PluginLog.Error(ex, "Could not get a sign-in code");
                this.OnPluginStatusChanged(Loupedeck.PluginStatus.Warning, "Could not get a code. On the T3 Code page, follow the steps to get one from the T3 Code app.");
                return;
            }
            ct.ThrowIfCancellationRequested();
            var copied = false;
            try
            {
                await ApprovalCode.Copy(code);
                copied = true;
            }
            catch (Exception ex)
            {
                PluginLog.Warning(ex, "Could not copy the sign-in code");
            }
            this.OnPluginStatusChanged(Loupedeck.PluginStatus.Warning,
                $"Sign-in code: {code}. " + (copied ? "It is copied to the clipboard. " : "") +
                "Enter it on the T3 Code page and choose Read only. It expires in 5 minutes.");
            PluginLog.Info("Sign-in code shown in the plugin status");
        }

        // The place of the New thread key on each page of the Threads folder, from 0 at the top left to 8 at the bottom right.
        public Int32 NewThreadCell
        {
            get => this.TryGetPluginSetting(NewThreadSetting, out var saved) && Int32.TryParse(saved, out var cell) && cell is >= 0 and < KeyLayout.PageSize
                ? cell : KeyLayout.PageSize - 1;
            set => this.SetPluginSetting(NewThreadSetting, value.ToString(), false);
        }

        // Brings T3 Code to the front and presses its New thread shortcut there.
        public void NewThread() => _ = Task.Run(async () =>
        {
            try
            {
                if (await ThreadOpener.BringToFront())
                {
                    this.ClientApplication.SendKeyboardShortcut(VirtualKeyCode.KeyO, ModifierKey.Command | ModifierKey.Shift);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Warning(ex, "Could not start a new thread");
            }
        });

        private String Token() => this.TryGetPluginSetting(TokenSetting, out var token) ? token : null;

        private void ClearToken()
        {
            this.DeletePluginSetting(TokenSetting);
            this._account.ReportLogout();
        }

        private void OnLogin(Object sender, EventArgs e) => this.BeginSignIn();

        private void OnLogout(Object sender, EventArgs e) => this.ClearToken();
    }
}
