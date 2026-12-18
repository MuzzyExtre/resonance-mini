package com.resonance.player.ui

import android.content.Intent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.QueueMusic
import androidx.compose.material.icons.outlined.Add
import androidx.compose.material.icons.outlined.Devices
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.MusicNote
import androidx.compose.material.icons.outlined.PersonOutline
import androidx.compose.material.icons.outlined.PlayArrow
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material.icons.outlined.Sensors
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.resonance.player.data.yandexImage
import com.resonance.player.ym.MY_WAVE
import com.resonance.player.ym.Wave

private const val YOUTUBE_MUSIC = "com.google.android.apps.youtube.music"

/** Раздел библиотеки: строка сбоку или клетка сетки */
private class Entry(
    val icon: ImageVector,
    val color: Color,
    val title: String,
    val note: String,
    val cover: String = "",
    val onClick: () -> Unit,
)

/**
 * Библиотека. side — узкая левая колонка, как на ПК: строки одна под другой.
 * Иначе весь экран телефона: разделы в два столбца, плейлисты листаются вбок — почти без прокрутки вниз.
 */
@Composable
fun Home(model: MainViewModel, side: Boolean, open: (Page) -> Unit) {
    val songs by model.songs.collectAsStateWithLifecycle()
    val saved by model.downloads.collectAsStateWithLifecycle()
    val queue by model.visibleQueue.collectAsStateWithLifecycle()
    val lists by model.playlists.collectAsStateWithLifecycle()
    val account by model.account.collectAsStateWithLifecycle()
    val ymLists by model.ymLists.collectAsStateWithLifecycle()
    val likes by model.playback.likes.collectAsStateWithLifecycle()
    val peers by model.peers.collectAsStateWithLifecycle()
    val folders = remember(songs) { songs.distinctBy { it.folder }.size }
    var naming by remember { mutableStateOf(false) }
    val context = LocalContext.current
    val uri = LocalUriHandler.current

    val own = listOf(
        Entry(Icons.Outlined.MusicNote, AllColor, "Все треки", count(songs.size)) { open(Page.Songs(Source.All)) },
        Entry(Icons.AutoMirrored.Outlined.QueueMusic, QueueColor, "Очередь", if (queue.isEmpty()) "Пусто" else count(queue.size)) {
            open(Page.Songs(Source.Queue))
        },
        Entry(Icons.Outlined.FolderOpen, FolderColor, "Папки", plural(folders, "папка", "папки", "папок")) { open(Page.Folders) },
        Entry(Icons.Outlined.Download, SavedColor, "Скачанное", if (saved.isEmpty()) "Пусто" else count(saved.size)) {
            open(Page.Songs(Source.Saved))
        },
        Entry(Icons.Outlined.Devices, DevicesColor, "Устройства", if (peers.isEmpty()) "Пульт по сети" else "Рядом: ${peers.size}") { open(Page.Devices) },
        Entry(Icons.Outlined.PlayArrow, YouTubeColor, "YouTube Music", "Приложение") {
            val intent = context.packageManager.getLaunchIntentForPackage(YOUTUBE_MUSIC)
            if (intent != null) context.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            else runCatching { uri.openUri("https://music.youtube.com/") }
        },
    )
    val yandex = if (account.signedIn) {
        listOf(
            Entry(Icons.Outlined.Sensors, WaveColor, "Моя волна", "Под ваш вкус") { open(Page.Waves) },
            Entry(Icons.Rounded.Favorite, LikedColor, "Мне нравится", if (likes.isEmpty()) "" else count(likes.size)) { open(model.liked()) },
        )
    } else {
        listOf(Entry(Icons.Outlined.PersonOutline, WaveColor, "Войти в Яндекс", "Волна, плейлисты, лайки и Станция") { open(Page.Settings) })
    }
    val mine = lists.map { list ->
        Entry(Icons.AutoMirrored.Outlined.QueueMusic, ListColor, list.name, count(list.songs.size), list.songs.firstOrNull()?.coverUrl(200).orEmpty()) {
            open(Page.Songs(Source.Local(list.name)))
        }
    }
    val theirs = ymLists.map { list ->
        Entry(Icons.AutoMirrored.Outlined.QueueMusic, YmColor, list.title, count(list.count), yandexImage(list.cover, 200)) {
            open(Page.Songs(Source.Yandex(list.kind, list.title, list.cover)))
        }
    }

    val state = rememberLazyListState()
    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(vertical = if (side) 6.dp else 10.dp)) {
        if (side) {
            val rows = { entries: List<Entry> -> items(entries) { LibRow(it.icon, it.color, it.title, it.note, it.cover, Modifier.padding(horizontal = 6.dp), it.onClick) } }
            rows(own)
            item { Section("Яндекс Музыка", Modifier.padding(horizontal = 6.dp)) }
            rows(yandex + theirs)
            item { Section("Плейлисты", Modifier.padding(horizontal = 6.dp)) { naming = true } }
            rows(mine)
        } else {
            item { Cells(own) }
            item { Section("Яндекс Музыка", Modifier.padding(start = 8.dp, top = 8.dp)) }
            item { Cells(yandex) }
            if (theirs.isNotEmpty()) item { Shelf(theirs) }
            item { Section("Плейлисты", Modifier.padding(8.dp, 8.dp, 8.dp, 0.dp)) { naming = true } }
            if (mine.isNotEmpty()) item { Shelf(mine) }
            else item { Label("Свои плейлисты — кнопка «+» или меню трека", 12.5f, Modifier.padding(horizontal = 18.dp), Faint, lines = 2) }
        }
    }

    if (naming) NameDialog(onDismiss = { naming = false }) {
        model.createPlaylist(it)
        naming = false
    }
}

@Composable
private fun Cells(entries: List<Entry>) = Column(Modifier.padding(horizontal = 10.dp), Arrangement.spacedBy(8.dp)) {
    entries.chunked(2).forEach { pair ->
        Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
            pair.forEach { entry ->
                val source = remember { MutableInteractionSource() }
                Row(
                    Modifier.weight(1f).bounce(source).clip(RoundedCornerShape(16.dp)).background(CardBack)
                        .clickable(source, ripple(), onClick = entry.onClick).padding(8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Tile(entry.icon, entry.color, 44.dp, 12.dp, entry.cover)
                    Column(Modifier.padding(start = 10.dp)) {
                        Label(entry.title, 14f, weight = FontWeight.SemiBold)
                        if (entry.note.isNotEmpty()) Label(entry.note, 12f, color = Faint)
                    }
                }
            }
        }
    }
}

/** Плейлисты листаются вбок */
@Composable
private fun Shelf(entries: List<Entry>) = LazyRow(
    contentPadding = PaddingValues(12.dp, 10.dp, 12.dp, 0.dp), horizontalArrangement = Arrangement.spacedBy(12.dp),
) {
    items(entries) { entry ->
        val source = remember { MutableInteractionSource() }
        Column(Modifier.width(104.dp).bounce(source).clickable(source, null, onClick = entry.onClick)) {
            Tile(entry.icon, entry.color, 104.dp, 16.dp, entry.cover)
            Label(entry.title, 13f, Modifier.padding(top = 6.dp), weight = FontWeight.SemiBold)
            Label(entry.note, 12f, color = Faint)
        }
    }
}

@Composable
fun Section(text: String, modifier: Modifier = Modifier, add: (() -> Unit)? = null) =
    Row(modifier.fillMaxWidth().height(42.dp).padding(start = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Label(text, 15f, Modifier.weight(1f), weight = FontWeight.Bold)
        if (add != null) IconBtn(Icons.Outlined.Add, "Новый плейлист", glyph = 21.dp, onClick = add)
    }

@Composable
fun LibRow(
    icon: ImageVector,
    color: Color,
    title: String,
    note: String,
    cover: String = "",
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) = Row(
    modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).clickable(onClick = onClick).padding(8.dp, 5.dp),
    verticalAlignment = Alignment.CenterVertically,
) {
    Tile(icon, color, 42.dp, 11.dp, cover)
    Column(Modifier.padding(start = 12.dp)) {
        Label(title, 14.5f)
        if (note.isNotEmpty()) Label(note, 12f, color = Faint)
    }
}

/** Шапка раздела: обложка со свечением, название и «играть» в одной строке, остальные кнопки — узким рядом */
@Composable
fun Head(
    kind: String,
    title: String,
    info: String,
    icon: ImageVector,
    color: Color,
    cover: String = "",
    play: (@Composable () -> Unit)? = null,
    actions: (@Composable () -> Unit)? = null,
) {
    val short = LocalShort.current
    val picture = coverBitmap(cover)
    val accent = remember(picture) { picture?.let(Covers::accent) }
    val band = deep(accent ?: color, if (accent != null) 0.5f else 0.62f).copy(alpha = 0.65f)
    // цвет проступает плавно и сверху, без резкой линии под поиском
    Column(Modifier.fillMaxWidth().background(Brush.verticalGradient(0f to Color.Transparent, 0.3f to band, 1f to Color.Transparent)).padding(top = if (short) 12.dp else 16.dp, bottom = 8.dp)) {
        Row(Modifier.padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
            Tile(icon, color, if (short) 60.dp else 84.dp, 16.dp, cover, Modifier.glow(accent ?: color, 16.dp, 18.dp, 0.6f))
            Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
                if (kind.isNotEmpty() && !short) Label(kind, 12.5f, color = Dim, weight = FontWeight.SemiBold)
                // самое длинное слово должно влезть в строку
                val longest = title.split(' ').maxOf { it.length }
                Label(title, if (longest <= 10 && title.length <= 22) 24f else 19f, weight = FontWeight.Bold, lines = 2)
                if (info.isNotEmpty()) Label(info, 13f, color = Dim, lines = 2)
            }
            play?.invoke()
        }
        if (actions != null) {
            Row(
                Modifier.fillMaxWidth().padding(top = 10.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 16.dp),
                Arrangement.spacedBy(8.dp), Alignment.CenterVertically,
            ) { actions() }
        }
    }
}

/** С подключённой колонкой можно выбрать, где играть Яндекс Музыку */
@Composable
fun Target(model: MainViewModel) {
    val station by model.station.collectAsStateWithLifecycle()
    val place by model.place.collectAsStateWithLifecycle()
    val device = place as? Place.Device
    if (!station.connected && device == null) return
    Chip("Здесь", place == Place.Phone || place is Place.App) { model.place.value = Place.Phone }
    if (station.connected) Chip("На Станции", place == Place.Station) { model.place.value = Place.Station }
    if (device != null) Chip("На ${device.peer.name}", true) {}
}

@Composable
fun Waves(model: MainViewModel) {
    val groups by model.waves.collectAsStateWithLifecycle()
    val current by model.playback.wave.collectAsStateWithLifecycle()
    var filter by rememberSaveable { mutableStateOf("") }
    val shown = remember(groups, filter) {
        val q = filter.trim()
        groups.mapNotNull { g ->
            val items = if (g.title.contains(q, true)) g.items else g.items.filter { it.title.contains(q, true) }
            if (items.isEmpty()) null else g.copy(items = items)
        }
    }
    LazyVerticalGrid(
        GridCells.Adaptive(100.dp), Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            Column {
                Head(
                    "Яндекс Музыка", "Моя волна", "Бесконечный поток под ваш вкус", Icons.Outlined.Sensors, WaveColor,
                    play = { RoundPlay(false, 54.dp) { model.wave(MY_WAVE) } },
                ) { Target(model) }
                Field(filter, "Найти волну: грустное, рок, бег…", Modifier.padding(horizontal = 16.dp), Icons.Outlined.Search) { filter = it }
                if (groups.isEmpty()) Paragraph("Загружаю волны…", Modifier.padding(18.dp))
                else if (shown.isEmpty()) Paragraph("Подходящих волн не нашлось. Попробуйте другое слово.", Modifier.padding(18.dp))
            }
        }
        shown.forEachIndexed { number, group ->
            item(span = { GridItemSpan(maxLineSpan) }) {
                Label(group.title.replaceFirstChar { it.uppercase() }, 17f, Modifier.padding(16.dp, 6.dp, 16.dp, 0.dp), weight = FontWeight.Bold)
            }
            items(group.items, key = { "$number:${it.id}" }) { WaveTile(it, it.id == current) { model.wave(it.id) } }
        }
    }
}

@Composable
private fun WaveTile(wave: Wave, on: Boolean, onClick: () -> Unit) {
    val color = remember(wave.color) {
        runCatching { Color(android.graphics.Color.parseColor(wave.color)) }.getOrDefault(Color(0xFF3A3D4A))
    }
    val source = remember { MutableInteractionSource() }
    Column(Modifier.bounce(source).clickable(source, null, onClick = onClick).padding(horizontal = 8.dp)) {
        val shape = RoundedCornerShape(20.dp)
        Art(
            coverBitmap(yandexImage(wave.image, 200), 200),
            Modifier.fillMaxWidth().aspectRatio(1f).glow(color, 20.dp, 12.dp, if (on) 0.9f else 0.45f).clip(shape).background(color)
                .then(if (on) Modifier.border(2.5.dp, Color.White, shape) else Modifier),
            20.dp,
        )
        Spacer(Modifier.height(6.dp))
        Label(wave.title, 13f, weight = if (on) FontWeight.Bold else FontWeight.SemiBold, lines = 2)
    }
}

@Composable
fun NameDialog(onDismiss: () -> Unit, onName: (String) -> Unit) {
    var name by rememberSaveable { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Label("Новый плейлист", 19f, weight = FontWeight.Bold) },
        text = { Field(name, "Название") { name = it.take(80) } },
        confirmButton = { TextButton(onClick = { onName(name) }, enabled = name.isNotBlank()) { Text("Создать") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Отмена") } },
    )
}
