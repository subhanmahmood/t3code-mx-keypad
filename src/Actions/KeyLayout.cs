namespace Loupedeck.T3CodePlugin
{
    using System;

    // Says what each key is for. Keys count from 1 and run on from one keypad page to the next.
    // Cells count from 0 at the top left of a page to 8 at the bottom right.
    public sealed class KeyLayout
    {
        public const Int32 PageSize = 9;

        // Fixed keys hold a thread each. A folder also has a Back key on its first page and a New thread key on every page.
        private readonly Boolean _folder;

        private KeyLayout(Boolean folder, Int32 keys, Int32 newThreadCell)
        {
            this._folder = folder;
            this.Keys = keys;
            this.NewThreadCell = newThreadCell;
        }

        public static KeyLayout Fixed(Int32 keys) => new(false, keys, -1);

        public static KeyLayout Folder(Int32 newThreadCell) => new(true, PageSize, newThreadCell);

        public Int32 Keys { get; set; }

        // -1 when there is no New thread key.
        public Int32 NewThreadCell { get; set; }

        public static Int32 CellOf(Int32 key) => (key - 1) % PageSize;

        // Folder pages needed for this many threads, plus the Back key.
        public static Int32 PagesFor(Int32 threads) => threads / (PageSize - 1) + 1;

        public Boolean IsNewThread(Int32 key) => this.NewThreadCell >= 0 && CellOf(key) == this.NewThreadCell;

        public Boolean IsClose(Int32 key) => this._folder && key == this.FirstOnPage(1);

        // The first key on the same page that is not New thread.
        public Int32 FirstOnPage(Int32 key)
        {
            var first = key - CellOf(key);
            return this.IsNewThread(first) ? first + 1 : first;
        }

        // The place in the thread list of the thread on this key, or -1 when the key is for something else.
        public Int32 ThreadIndex(Int32 key) => this.IsNewThread(key) ? -1 : this.Position(key) - (this._folder ? 1 : 0);

        // The place in the pull request list, which follows its Back key, or -1.
        public Int32 PullRequestIndex(Int32 key, Int32 backKey) =>
            key > backKey && !this.IsNewThread(key) ? this.Position(key) - this.Position(backKey) - 1 : -1;

        // How many keys before this one are not New thread.
        private Int32 Position(Int32 key) =>
            key - 1 - (this.NewThreadCell < 0 ? 0 : (key - 1 + PageSize - 1 - this.NewThreadCell) / PageSize);
    }
}
