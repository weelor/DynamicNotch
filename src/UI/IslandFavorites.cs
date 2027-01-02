namespace DynamicNotch;

internal sealed partial class IslandView
{
    TrackKey? pressedTrack;
    SavedSong? pressedSong;
    int songPage, feedbackVersion;
    string copyFeedback = "";
    const int SongsPerPage = 4;
    FavoriteSongs Library => app.Favorites;
    int LastSongPage => Math.Max(0, (Library.Songs.Length - 1) / SongsPerPage);
    bool ShowingSaveStatus => Library.Busy || Library.Message.Length != 0;

    void ArtistLine(double x, double y, double size, double max)
    {
        string line = Library.Busy ? T("Сохраняю…","Saving…") :
            ShowingSaveStatus ? Library.Message : Music.Artist;
        Label(line, x, y, size, ShowingSaveStatus ? white : muted, max);
    }

    void HeartButton(double x, double y, double size)
    {
        var saved = Library.Saved;
        Button("favorite", Library.Busy ? "dots" : saved != null ? "heartFill" : "heart",
            x, y, saved?.Confirmed == true ? pink : white, size, 34, false, !Library.Busy && Music.Track != null);
    }

    void ChangeSongs(int step)
    {
        songPage = Math.Clamp(songPage + step, 0, LastSongPage);
        InvalidateVisual();
    }

    SavedSong? SongAt(string action)
    {
        if (!action.StartsWith("copySong") && !action.StartsWith("forgetSong")) return null;
        int row = action[^1] - '0';
        return row is >= 0 and < SongsPerPage ? Library.Songs.ElementAtOrDefault(songPage * SongsPerPage + row) : null;
    }

    async Task CopySong(SavedSong song)
    {
        int version = ++feedbackVersion;
        string message;
        try
        {
            await app.Clips.Write(ClipData.FromText(song.Caption),true,CancellationToken.None);
            message = T("Скопировано","Copied");
        }
        catch (Exception e) { Issue(e); message = T("Ошибка копирования","Copy failed"); }
        if (version != feedbackVersion) return;
        copyFeedback = message;
        InvalidateVisual();
        await Task.Delay(1500);
        if (version != feedbackVersion) return;
        copyFeedback = "";
        InvalidateVisual();
    }

    void FavoritePage()
    {
        var songs = Library.Songs;
        songPage = Math.Min(songPage,LastSongPage);
        Button("music","left",32,30,white);
        var caption = copyFeedback.Length > 0 ? copyFeedback :
            Library.Message.Length > 0 ? Library.Message : T("Любимые треки","Favorite songs") + "  ·  " + songs.Length;
        Label(caption,56,29,17,white,tw-176,true);
        if (songs.Length == 0)
        {
            Symbols.Draw(dc,"heart",tw/2,120,31,pink);
            Label(Library.Error ? T("Список недоступен","List unavailable") :
                T("Нажми на сердце рядом с треком","Tap the heart next to a song"),tw/2,164,15,white,tw-45,true,1);
            return;
        }
        if (LastSongPage > 0)
        {
            Label($"{songPage+1}/{LastSongPage+1}",tw-100,30,12,muted,58,false,2);
            Button("earlierSongs","left",tw-77,30,muted,17,32,false,songPage>0);
            Button("laterSongs","right",tw-36,30,muted,17,32,false,songPage<LastSongPage);
        }
        for (int i=0; i<SongsPerPage; i++)
        {
            int index = songPage*SongsPerPage + i;
            if (index >= songs.Length) break;
            var song = songs[index];
            double y = 81 + i*50;
            Box(glass,20,y-23,tw-40,46,13);
            Symbols.Draw(dc,"heartFill",42,y,16,song.Confirmed ? pink : muted);
            Label(song.Title,62,y-9,14,white,tw-164,true);
            Label(song.Artist.Length == 0 ? song.Player : song.Artist+"  ·  "+song.Player,62,y+9,12,muted,tw-164);
            Hit("copySong"+i,20,y-23,tw-114,46);
            Button("copySong"+i,"copy",tw-77,y,muted,17,32);
            Button("forgetSong"+i,"x",tw-42,y,muted,16,30,false,!Library.Busy);
        }
    }
}
