package com.resonance.player.ui

import android.content.Context
import android.content.Intent
import androidx.compose.foundation.background
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.QueueMusic
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.DownloadDone
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.MoreVert
import androidx.compose.material.icons.outlined.MusicNote
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Schedule
import androidx.compose.material.icons.outlined.Shuffle
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.resonance.player.data.Song
import com.resonance.player.data.yandexImage
import com.resonance.player.ym.LIKED_KIND

fun share(context: Context, text: String) {
    val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, text)
    context.startActivity(Intent.createChooser(send, "Поделиться"))
}

@Composable
fun SongList(model: MainViewModel, source: Source, now: Now) {
    val library by model.songs.collectAsStateWithLifecycle()
    val saved by model.downloads.collectAsStateWithLifecycle()
    val queue by model.visibleQueue.collectAsStateWithLifecycle()
    val lists by model.playlists.collectAsStateWithLifecycle()
    val yandex by model.ymSongs.collectAsStateWithLifecycle()
    val loading = source is Source.Yandex && yandex.songs == null

    LaunchedEffect(source) { if (source is Source.Yandex) model.openYandex(source) }

    val songs = when (source) {
        Source.All -> library
        Source.Saved -> saved
        Source.Queue -> queue
        is Source.Folder -> remember(library, source) { library.filter { it.folder == source.path } }
        is Source.Local -> lists.find { it.name == source.name }?.songs.orEmpty()
        is Source.Yandex -> yandex.songs.orEmpty()
    }
    val info = if (loading) "Загружаю…" else remember(songs) {
        if (songs.isEmpty()) "Пока пусто" else "${count(songs.size)}, ${long(songs.sumOf { it.duration })}"
    }
    val state = rememberLazyListState()

    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(bottom = 12.dp)) {
        item {
            val play = @Composable {
                val mine = source == Source.Queue && now.place == Place.Phone
                RoundPlay(mine && now.playing, 54.dp) { if (songs.isNotEmpty()) model.playAll(source, songs) }
            }
            val mix = @Composable { Pill("Вперемешку", Icons.Outlined.Shuffle) { model.shuffle(songs) } }
            when (source) {
                Source.All -> Head("Библиотека", "Все треки", info, Icons.Outlined.MusicNote, AllColor, play = play) {
                    mix()
                    Pill("Обновить", Icons.Outlined.Refresh, onClick = model::rescan)
                }
                Source.Saved -> Head("Библиотека", "Скачанное", info, Icons.Outlined.Download, SavedColor, play = play) { mix() }
                Source.Queue -> Head("Сейчас играет", "Очередь", info, Icons.AutoMirrored.Outlined.QueueMusic, QueueColor, play = play)
                is Source.Folder -> Head("Папка", folderName(source.path), info, Icons.Outlined.FolderOpen, FolderColor, play = play) { mix() }
                is Source.Local -> Head("Плейлист", source.name, info, Icons.AutoMirrored.Outlined.QueueMusic, ListColor, play = play) {
                    mix()
                    PlaylistMenu { model.deletePlaylist(source.name); model.pages.removeLastOrNull() }
                }
                is Source.Yandex -> Head(
                    "Яндекс Музыка", source.title, info,
                    if (source.kind == LIKED_KIND) Icons.Rounded.Favorite else Icons.AutoMirrored.Outlined.QueueMusic,
                    if (source.kind == LIKED_KIND) LikedColor else YmColor, yandexImage(source.cover, 400), play,
                ) {
                    mix()
                    Pill("Скачать все", Icons.Outlined.Download) { if (songs.isNotEmpty()) model.playback.download(songs) }
                    Target(model)
                }
            }
        }
        if (source is Source.Yandex) {
            yandex.error?.let { item { Paragraph(it, Modifier.padding(18.dp)) } }
        }
        if (source == Source.All && songs.isEmpty()) {
            item { Paragraph("Разрешите доступ к музыке в настройках Android и положите файлы на телефон.", Modifier.padding(18.dp)) }
        }
        itemsIndexed(songs) { index, song ->
            SongRow(
                model, song, index + 1, song.key == now.key, now.playing,
                onClick = {
                    when {
                        song.key == now.key -> model.toggle()
                        source == Source.Queue -> model.jumpTo(index, song)
                        else -> model.play(songs, index)
                    }
                },
                removeLabel = when (source) {
                    Source.Queue -> "Убрать из очереди"
                    Source.Saved -> "Удалить скачанное"
                    is Source.Local -> "Убрать из плейлиста"
                    else -> null
                },
                onRemove = {
                    when (source) {
                        Source.Queue -> model.removeQueued(index, song)
                        Source.Saved -> model.removeDownload(song)
                        is Source.Local -> model.removeFrom(source.name, song)
                        else -> {}
                    }
                },
            )
        }
    }
}

fun folderName(path: String) = path.substringAfterLast('/').ifEmpty { "Память телефона" }

@Composable
private fun PlaylistMenu(onDelete: () -> Unit) {
    var menu by remember { mutableStateOf(false) }
    Box {
        IconBtn(Icons.Outlined.MoreVert, "Действия с плейлистом") { menu = true }
        Menu(menu, { menu = false }) { MenuRow("Удалить плейлист") { menu = false; onDelete() } }
    }
}

@Composable
fun SongRow(
    model: MainViewModel,
    song: Song,
    number: Int,
    current: Boolean,
    playing: Boolean,
    onClick: () -> Unit,
    removeLabel: String? = null,
    onRemove: () -> Unit = {},
) {
    val saved by model.downloads.collectAsStateWithLifecycle()
    val loading by model.playback.downloading.collectAsStateWithLifecycle()
    var menu by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 6.dp).clip(RoundedCornerShape(12.dp))
            .combinedClickable(onClick = onClick, onLongClick = { menu = true }).padding(start = 4.dp, top = 5.dp, bottom = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.width(32.dp).padding(end = 6.dp), contentAlignment = Alignment.Center) {
            if (current) Bars(playing) else Label("$number", 13f, color = Faint)
        }
        Cover(song.coverUrl(100), Modifier.size(44.dp))
        Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
            Label(song.title, 15f, color = if (current) LocalAccent.current else androidx.compose.ui.graphics.Color.White)
            Label(song.artist, 13f, Modifier.padding(top = 1.dp), Dim)
        }
        if (song.key in loading) CircularProgressIndicator(Modifier.padding(end = 8.dp).size(15.dp), strokeWidth = 2.dp)
        else if (song.isYandex && saved.any { it.key == song.key }) {
            Icon(Icons.Outlined.DownloadDone, "Скачан", Modifier.padding(end = 8.dp).size(15.dp), tint = Faint)
        }
        Label(time(song.duration), 13f, color = Dim)
        Box {
            IconBtn(Icons.Outlined.MoreVert, "Действия с треком", size = 40.dp, glyph = 19.dp, tint = Faint) { menu = true }
            if (menu) SongMenu(model, song, removeLabel, onRemove) { menu = false }
        }
    }
}

@Composable
fun SongMenu(model: MainViewModel, song: Song, removeLabel: String?, onRemove: () -> Unit, close: () -> Unit) {
    val context = LocalContext.current
    val lists by model.playlists.collectAsStateWithLifecycle()
    val likes by model.playback.likes.collectAsStateWithLifecycle()
    var choosing by remember { mutableStateOf(false) }
    var naming by remember { mutableStateOf(false) }
    if (naming) {
        return NameDialog(close) {
            model.createPlaylist(it)
            model.addTo(it.trim(), song)
            close()
        }
    }
    Menu(true, close) {
        @Composable
        fun item(text: String, action: () -> Unit) = MenuRow(text) { action(); close() }

        if (song.key.startsWith("queue:") || song.key.startsWith("remote:")) {
            if (removeLabel != null) item(removeLabel, onRemove)
        } else if (choosing) {
            MenuRow("Новый плейлист…") { naming = true }
            lists.forEach { list -> item(list.name) { model.addTo(list.name, song) } }
        } else {
            item("Играть следующим") { model.queueSong(song, true) }
            item("В очередь") { model.queueSong(song, false) }
            MenuRow("В плейлист…") { choosing = true }
            if (song.isYandex) {
                item("Волна по треку") { model.wave("track:${song.ymId}") }
                item(if (song.ymId in likes) "Убрать из «Мне нравится»" else "Мне нравится") { model.rate(song, "likes") }
                item("Скачать — играть без сети") { model.playback.download(listOf(song)) }
            }
            item("Поделиться") { share(context, "${song.artist} — ${song.title}\n${model.link(song, song.title, song.artist)}") }
            if (removeLabel != null) item(removeLabel, onRemove)
        }
    }
}

@Composable
fun Folders(model: MainViewModel, open: (Page) -> Unit) {
    val songs by model.songs.collectAsStateWithLifecycle()
    val folders = remember(songs) { songs.groupBy { it.folder }.toList().sortedBy { folderName(it.first).lowercase() } }
    val state = rememberLazyListState()
    LazyColumn(Modifier.fillMaxSize().soften(state), state) {
        item {
            Head("Библиотека", "Папки с музыкой", plural(folders.size, "папка", "папки", "папок"), Icons.Outlined.FolderOpen, FolderColor) {
                Pill("Перечитать", Icons.Outlined.Refresh, onClick = model::rescan)
            }
        }
        items(folders, key = { it.first }) { (path, inside) ->
            Box(Modifier.padding(horizontal = 8.dp)) {
                LibRow(Icons.Outlined.FolderOpen, FolderColor, folderName(path), count(inside.size)) { open(Page.Songs(Source.Folder(path))) }
            }
        }
        item { Paragraph("Папки находит сам Android: положите музыку на телефон, и она появится здесь.", Modifier.padding(18.dp)) }
    }
}

@Composable
fun Search(model: MainViewModel, query: String, now: Now, open: (Page) -> Unit) {
    val library by model.songs.collectAsStateWithLifecycle()
    val yandex by model.found.collectAsStateWithLifecycle()
    val account by model.account.collectAsStateWithLifecycle()
    val groups by model.waves.collectAsStateWithLifecycle()
    val q = query.trim()
    val own = remember(q, library) {
        library.filter { it.title.contains(q, true) || it.artist.contains(q, true) || it.album.contains(q, true) }.take(100)
    }
    val waves = remember(q, groups) { groups.flatMap { it.items }.distinctBy { it.id }.filter { it.title.contains(q, true) }.take(3) }
    val remote = yandex.songs.orEmpty()
    val state = rememberLazyListState()
    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(bottom = 12.dp)) {
        item {
            Column(Modifier.padding(18.dp, 20.dp, 18.dp, 4.dp)) {
                Label("Поиск", 13f, weight = FontWeight.SemiBold)
                Label(q, 30f, weight = FontWeight.Bold, lines = 2)
            }
        }
        items(waves, key = { it.id }) { wave ->
            Pill("Волна: ${wave.title}", null, Modifier.padding(18.dp, 4.dp)) { model.wave(wave.id) }
        }
        if (own.isNotEmpty()) {
            item { Box(Modifier.padding(horizontal = 8.dp)) { Section("На телефоне") } }
            itemsIndexed(own) { i, song -> SongRow(model, song, i + 1, song.key == now.key, now.playing, { model.play(own, i) }) }
        }
        if (remote.isNotEmpty()) {
            item { Box(Modifier.padding(horizontal = 8.dp)) { Section("Яндекс Музыка") } }
            itemsIndexed(remote) { i, song -> SongRow(model, song, i + 1, song.key == now.key, now.playing, { model.play(remote, i) }) }
        }
        val note = when {
            yandex.songs == null -> "Ищу в Яндекс Музыке…"
            yandex.error != null -> yandex.error
            own.isEmpty() && remote.isEmpty() -> "Ничего не нашлось по «$q»"
            else -> null
        }
        if (note != null) item { Paragraph(note, Modifier.padding(18.dp)) }
        if (!account.signedIn) {
            item { Pill("Войти, чтобы искать в Яндекс Музыке", null, Modifier.padding(18.dp, 6.dp)) { open(Page.Settings) } }
        }
    }
}
