namespace Loupedeck.T3CodePlugin
{
    using System;

    // Three keypad pages of keys, placed one by one. Key 1 shows the thread that most needs attention.
    public class ThreadKeyCommand : PluginDynamicCommand
    {
        private const Int32 Slots = 27;
        private ThreadBoard _board;

        public ThreadKeyCommand()
        {
            // The plugin draws the whole key. Otherwise the service shrinks the image and draws the name over it.
            this.IsWidget = true;
            for (var i = 1; i <= Slots; i++)
            {
                this.AddParameter(i.ToString(), $"Thread {i}", "Threads");
            }
        }

        protected override Boolean OnLoad()
        {
            this._board = new ThreadBoard((T3CodePlugin)this.Plugin, KeyLayout.Fixed(Slots), this.ActionImageChanged);
            this._board.Start();
            return true;
        }

        protected override Boolean OnUnload()
        {
            this._board?.Stop();
            return true;
        }

        protected override Boolean ProcessButtonEvent2(String actionParameter, DeviceButtonEvent2 buttonEvent) =>
            this._board.ProcessButtonEvent(actionParameter, buttonEvent);

        protected override void RunCommand(String actionParameter) => this._board.RunCommand(actionParameter);

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize) =>
            this._board?.Draw(actionParameter, imageSize);
    }
}
