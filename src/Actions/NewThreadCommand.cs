namespace Loupedeck.T3CodePlugin
{
    using System;

    using Loupedeck.T3CodePlugin.Render;

    // A New thread key for any keypad page. The Threads folder has its own.
    public class NewThreadCommand : PluginDynamicCommand
    {
        public NewThreadCommand()
            : base("New Thread", "Opens T3 Code and starts a new thread", "Threads") => this.IsWidget = true;

        protected override void RunCommand(String actionParameter) => ((T3CodePlugin)this.Plugin).NewThread();

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            using var probe = new BitmapBuilder(imageSize);
            return BitmapImage.FromArray(KeyRenderer.NewThread(probe.Width, "T3 Code", new Motion(0)));
        }
    }
}
