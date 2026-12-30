namespace Loupedeck.T3CodePlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    using Loupedeck.T3CodePlugin.Render;

    // One key that opens every thread. The keypad's page buttons move through them, and pages are added as threads appear.
    public class ThreadFolder : PluginDynamicFolder
    {
        private ThreadBoard _board;
        private volatile Boolean _open;

        public ThreadFolder()
        {
            this.DisplayName = "All Threads";
            this.Description = "Shows every thread. Use the keypad's page buttons to see more.";
            this.GroupName = "Threads";
            this.SupportedDevices = DeviceType.Loupedeck70; // The layout is for the MX Creative Keypad's pages of nine keys.
        }

        private T3CodePlugin T3 => (T3CodePlugin)this.Plugin;

        private Int32 KeysNeeded => KeyLayout.PagesFor(this.T3.Monitor.Threads.Count) * KeyLayout.PageSize;

        public override Boolean Load()
        {
            this._board = new ThreadBoard(this.T3, KeyLayout.Folder(this.T3.NewThreadCell), this.CommandImageChanged)
            {
                Close = this.Close,
                NewThreadMoved = cell => this.T3.NewThreadCell = cell,
                Tick = this.AddPages,
            };
            this._board.Hide();
            this._board.Start();
            return true;
        }

        public override Boolean Unload()
        {
            this._board?.Stop();
            return true;
        }

        public override Boolean Activate()
        {
            // The plugin draws the whole key, as in ThreadKeyCommand. Folders have no IsWidget of their own.
            if (this.Plugin.TryGetAction(this.CommandName, out var action))
            {
                action.SetWidget(true);
            }
            else
            {
                PluginLog.Warning("Could not mark the folder's keys as drawn by the plugin");
            }
            this._open = true;
            this._board.Show();
            return true;
        }

        public override Boolean Deactivate()
        {
            this._open = false;
            this._board.Hide();
            return true;
        }

        // The Back key is part of the layout, so the service adds no navigation keys.
        public override PluginDynamicFolderNavigation GetNavigationArea(DeviceType _) => PluginDynamicFolderNavigation.None;

        // The service splits these into pages of nine and moves between them with the page buttons.
        public override IEnumerable<String> GetButtonPressActionNames(DeviceType deviceType)
        {
            this._board.Layout.Keys = this._open ? Math.Max(this._board.Layout.Keys, this.KeysNeeded) : this.KeysNeeded;
            return Enumerable.Range(1, this._board.Layout.Keys).Select(key => this.CreateCommandName(key.ToString())).ToList();
        }

        // The service returns to the first page when the list of keys changes. So an open folder only gains pages,
        // and drops empty ones the next time it is opened.
        private void AddPages()
        {
            if (this._open && !this._board.ShowsPullRequests && this.KeysNeeded > this._board.Layout.Keys)
            {
                this.ButtonActionNamesChanged();
            }
        }

        public override Boolean ProcessButtonEvent2(String actionParameter, DeviceButtonEvent2 buttonEvent) =>
            this._board.ProcessButtonEvent(actionParameter, buttonEvent);

        public override void RunCommand(String actionParameter) => this._board.RunCommand(actionParameter);

        public override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize) =>
            this._board.Draw(actionParameter, imageSize);

        public override BitmapImage GetButtonImage(PluginImageSize imageSize)
        {
            using var probe = new BitmapBuilder(imageSize);
            return BitmapImage.FromArray(KeyRenderer.FolderIcon(probe.Width));
        }
    }
}
