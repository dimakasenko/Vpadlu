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
    // Weak keys let evicted tracks leave memory together with the search index.
    sealed record SearchText(string Artist,string Title,string Folded);
    static readonly ConditionalWeakTable<SongItem,SearchText> searchText=new();

    static string Searchable(SongItem song)
    {
        if (searchText.TryGetValue(song,out var index) && index.Artist==song.Artist && index.Title==song.Name)
            return index.Folded;
        string folded=FoldLike(song.Artist+" "+song.Name);
        searchText.AddOrUpdate(song,new(song.Artist,song.Name,folded));
        return folded;
    }
    internal static SongItem[] FindLikedTracks(List<SongItem> songs,string query)
    {
        var words=FoldLike(query).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if (words.Length==0) return songs.ToArray();
        return songs.Where(song=>{
            var text=Searchable(song);
            foreach (var word in words) if (!text.Contains(word,StringComparison.Ordinal)) return false;
            return true;
        }).ToArray();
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
