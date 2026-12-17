using System.Text;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NaPovtore;

public partial class MainWindow
{
    bool InLikes=>tab=="Likes" && detail==null && !Connection.IsVisible;
    int filterRevision;
    internal IEnumerable<SongItem> VisibleTracks=>InLikes && Rows.ItemsSource is SongItem[] shown ? shown : rows;

    static string FoldLike(string text)=>text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('ё','е');
    // One compact UTF-8 block per list. Reuse it across keystrokes, including
    // the output buffer. Rebuild only if a page or the metadata changes.
    sealed class LikesIndex
    {
        (string Artist, string Title)[] entries = [];
        readonly System.Buffers.ArrayBufferWriter<byte> text = new();
        int[] ends = [], matches = [];

        bool Current(List<SongItem> songs)
        {
            if (entries.Length != songs.Count) return false;
            for (int i=0; i<songs.Count; i++)
                if (entries[i] != (songs[i].Artist, songs[i].Name)) return false;
            return true;
        }

        internal SongItem[] Find(List<SongItem> songs, string query)
        {
            if (!Current(songs))
            {
                text.ResetWrittenCount();
                entries = new (string,string)[songs.Count];
                ends = new int[songs.Count];
                matches = new int[songs.Count];
                for (int i=0; i<songs.Count; i++)
                {
                    var song = songs[i];
                    entries[i] = (song.Artist, song.Name);
                    var value = FoldLike(song.Artist+" "+song.Name);
                    int n = Encoding.UTF8.GetBytes(value, text.GetSpan(Encoding.UTF8.GetMaxByteCount(value.Length)));
                    text.Advance(n);
                    ends[i] = text.WrittenCount;
                }
            }
            int count = RustCore.Filter(text.WrittenSpan, ends, Encoding.UTF8.GetBytes(FoldLike(query)), matches);
            var result = new SongItem[count];
            for (int i=0; i<count; i++) result[i] = songs[matches[i]];
            return result;
        }
    }

    static readonly ConditionalWeakTable<List<SongItem>,LikesIndex> searchText = new();
    internal static SongItem[] FindLikedTracks(List<SongItem> songs,string query)
    {
        if (songs.Count == 0 || string.IsNullOrWhiteSpace(query)) return songs.ToArray();
        return searchText.GetValue(songs, static _ => new LikesIndex()).Find(songs,query);
    }

    void ClearLikesFilter(object sender,RoutedEventArgs e)
    {
        LikesQuery.Clear();
        LikesQuery.Focus();
    }
    void LikesKey(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Enter)
        {
            e.Handled=true;
            if (VisibleTracks.Any()) { Rows.Focus(); StartList(sender,e); }
        }
    }

    void FilterLikes(object sender,TextChangedEventArgs e)
    {
        bool empty=LikesQuery.Text.Length==0;
        LikesPlaceholder.Visibility=empty ? Visibility.Visible : Visibility.Collapsed;
        ClearLikesQuery.Visibility=empty ? Visibility.Collapsed : Visibility.Visible;
        if (InLikes && rows.Count!=0) ShowLikedTracks(false);
    }

    // Only the displayed list changes. Pagination, unlikes and the full collection
    // continue to operate on 'rows', including when no visible item matches.
    void ShowLikedTracks(bool keepPosition)
    {
        int revision=++filterRevision;
        var query=LikesQuery.Text.Trim();
        var shown=FindLikedTracks(rows,query);
        Rows.ItemsSource=shown;
        Rows.SelectedItem=shown.FirstOrDefault(x=>x.Link==current?.Link);
        PlayAll.Visibility=shown.Any(t=>!t.IsPlaylist) ? Visibility.Visible : Visibility.Collapsed;
        Sub.Text=query.Length==0 ? "SoundCloud   ·   "+rows.Count : $"{shown.Length}  /  {rows.Count}";
        Rows.Visibility=shown.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        Blank.Visibility=shown.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        if (shown.Length==0)
        {
            EmptyTitle.Text=eva ? "該当曲なし" : "Совпадений нет";
            EmptyText.Text=eva ? "曲名またはアーティスト名で検索" : "Попробуй другое название трека или имя исполнителя.";
            EmptyAction.Content=eva ? "検索解除" : "Сбросить поиск";
            emptyAction=()=>ClearLikesFilter(this,new());
            EmptyAction.Visibility=Visibility.Visible;
            Loading.Visibility=Visibility.Collapsed;
        }
        else if (!keepPosition) Rows.ScrollIntoView(shown[0]);
        if (query.Length>0 && More.Visibility==Visibility.Visible && More.IsEnabled)
            _=SearchOlderLikes(revision);
    }

    async Task SearchOlderLikes(int revision)
    {
        // Debounce input. Read one page at a time and stop on navigation, edits,
        // failure or an exhausted collection. No search terms leave this window.
        await Task.Delay(550);
        while (!closed && revision==filterRevision && InLikes && browsing!=null)
            await Task.Delay(250);
        if (closed || revision!=filterRevision || !InLikes ||
            !More.IsVisible || !More.IsEnabled || WindowState==WindowState.Minimized) return;
        if (Rows.Items.Count==0)
        {
            EmptyTitle.Text=eva ? "検索中" : "Ищу в более ранних лайках…";
            Loading.Visibility=Visibility.Visible;
        }
        await ShowTab("Likes",reload:true,more:true,automatic:true);
        if (closed || revision!=filterRevision || !InLikes || Rows.Items.Count!=0) return;
        Loading.Visibility=Visibility.Collapsed;
        EmptyTitle.Text=eva ? "該当曲なし" : "В загруженных лайках совпадений нет";
    }
}
