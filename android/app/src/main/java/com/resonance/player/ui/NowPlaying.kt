package com.resonance.player.ui

import android.content.ClipboardManager
import android.content.Intent
import android.graphics.Bitmap
import android.os.SystemClock
import android.provider.Settings
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.wrapContentWidth
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.VolumeDown
import androidx.compose.material.icons.automirrored.outlined.VolumeUp
import androidx.compose.material.icons.outlined.Bedtime
import androidx.compose.material.icons.outlined.Computer
import androidx.compose.material.icons.outlined.Devices
import androidx.compose.material.icons.outlined.KeyboardArrowDown
import androidx.compose.material.icons.outlined.Link
import androidx.compose.material.icons.outlined.MoreHoriz
import androidx.compose.material.icons.outlined.MusicNote
import androidx.compose.material.icons.outlined.Repeat
import androidx.compose.material.icons.outlined.RepeatOne
import androidx.compose.material.icons.outlined.Sensors
import androidx.compose.material.icons.outlined.Shuffle
import androidx.compose.material.icons.outlined.SkipNext
import androidx.compose.material.icons.outlined.SkipPrevious
import androidx.compose.material.icons.outlined.Smartphone
import androidx.compose.material.icons.outlined.Speaker
import androidx.compose.material.icons.outlined.ThumbDown
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material.icons.rounded.ThumbDown
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.media3.common.Player
import com.resonance.player.ym.LIKED_KIND
import com.resonance.player.ym.MY_WAVE
import com.resonance.player.ym.Phase
import kotlin.math.abs

private const val COVER = 0
private const val WORDS = 1
private const val QUEUE = 2

/**
 * Плеер на весь экран, без прокрутки: обложка занимает всё, что осталось от кнопок.
 * Вбок — другой трек, вниз — свернуть. На боку обложка слева, управление справа.
 */
@Composable
fun NowPlaying(
    model: MainViewModel,
    now: Now,
    art: Bitmap?,
    sheet: Sheet,
    swipe: TrackSwipe,
    gestures: PlayerGestures,
    sideways: Boolean,
    open: (Page) -> Unit,
    onClose: () -> Unit,
) {
    var tab by rememberSaveable { mutableIntStateOf(COVER) }
    var width by remember { mutableFloatStateOf(0f) }
    SideEffect { sheet.coverShown = sideways || tab == COVER }
    val band = if (art != null) deep(LocalAccent.current, 0.45f) else Color(0xFF2E2E36)

    val plates = LocalPlates.current
    Box(Modifier.fillMaxSize().clickable(interactionSource = null, indication = null) {}.playerGestures(gestures) { width }) {
        // на телефоне — во весь экран, без рамки: её углы не совпадали бы с углами экрана
        Box(
            Modifier.fillMaxSize().rise(sheet, 0f).then(if (plates) Modifier.safeDrawingPadding().padding(8.dp).plate() else Modifier)
                .background(Brush.verticalGradient(0f to band.copy(alpha = 0.48f), 0.7f to Color.Transparent))
        )
        Box(Modifier.fillMaxSize().safeDrawingPadding().padding(if (plates) 8.dp else 0.dp)) {
        val cover = @Composable { modifier: Modifier -> CoverStage(now, sheet, swipe, modifier.onSizeChanged { width = it.width.toFloat() }) }
        if (sideways) {
            Row(Modifier.fillMaxSize()) {
                cover(Modifier.weight(0.85f).fillMaxHeight())
                Column(Modifier.weight(1f).fillMaxHeight().rise(sheet).padding(end = 18.dp)) {
                    Tabs(tab, { tab = it }, onClose)
                    if (tab == COVER) {
                        Column(Modifier.weight(1f), Arrangement.SpaceEvenly) {
                            Title(model, now, swipe)
                            Controls(model, now)
                            Tools(model, now, open)
                        }
                    } else {
                        Panel(tab, model, now, art, band, Modifier.weight(1f))
                        Controls(model, now)
                    }
                }
            }
        } else {
            Column(Modifier.fillMaxSize()) {
                Box(Modifier.rise(sheet, 0f).padding(start = 12.dp, end = 4.dp)) { Tabs(tab, { tab = it }, onClose) }
                AnimatedContent(
                    tab, Modifier.weight(1f).fillMaxWidth(),
                    // без обрезки: обложка летит сюда из нижней полосы
                    transitionSpec = { fadeIn(tween(260)) togetherWith fadeOut(tween(180)) using null },
                    label = "tab",
                ) { shown ->
                    if (shown == COVER) cover(Modifier.fillMaxSize())
                    else Panel(shown, model, now, art, band, Modifier.rise(sheet).padding(horizontal = 12.dp))
                }
                Column(Modifier.rise(sheet).padding(18.dp, 6.dp, 18.dp, if (LocalShort.current) 6.dp else 14.dp)) {
                    Title(model, now, swipe)
                    Controls(model, now)
                    Tools(model, now, open)
                }
            }
        }
        }
    }
}

@Composable
private fun Tabs(tab: Int, onTab: (Int) -> Unit, onClose: () -> Unit) =
    Row(Modifier.fillMaxWidth().height(54.dp), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
        Chip("Трек", tab == COVER) { onTab(COVER) }
        Chip("Текст", tab == WORDS) { onTab(WORDS) }
        Chip("Очередь", tab == QUEUE) { onTab(QUEUE) }
        Spacer(Modifier.weight(1f))
        IconBtn(Icons.Outlined.KeyboardArrowDown, "Свернуть", glyph = 28.dp, tint = Color.White, onClick = onClose)
    }

/** Обложка с соседями по бокам: едут за пальцем, чуть поворачиваясь и уменьшаясь */
@Composable
private fun CoverStage(now: Now, sheet: Sheet, swipe: TrackSwipe, modifier: Modifier) {
    val accent = LocalAccent.current
    // на паузе обложка отступает, с музыкой — возвращается
    val breath by animateFloatAsState(if (now.playing) 1f else 0.9f, spring(0.6f, 220f), label = "breath")
    BoxWithConstraints(
        // соседи не должны вылезать на кнопки; пока обложка летит из полосы, не обрезаем
        modifier.graphicsLayer { clip = sheet.progress.value >= 1f },
        contentAlignment = Alignment.Center,
    ) {
        val side = minOf(maxWidth - 44.dp, maxHeight - 36.dp).coerceIn(80.dp, 520.dp)
        val travel = constraints.maxWidth.toFloat()
        Box(Modifier.size(side).place { sheet.big = it }) {
            Slots(
                swipe, now, Modifier.fillMaxSize().morph(sheet),
                { x ->
                    val k = abs(x)
                    translationX = x * travel
                    rotationY = -x * 28f
                    cameraDistance = 14f * density
                    alpha = 1 - k * 0.35f
                    val scale = (1 - k * 0.16f) * mix(1f, breath, sheet.progress.value)
                    scaleX = scale
                    scaleY = scale
                },
            ) { slot, current ->
                val picture = slot.art ?: coverBitmap(slot.cover)
                Art(
                    picture, Modifier.size(side).then(if (current && picture != null) Modifier.glow(accent, 20.dp, 22.dp, 0.5f) else Modifier),
                    20.dp, 64.dp,
                )
            }
        }
    }
}

@Composable
private fun Title(model: MainViewModel, now: Now, swipe: TrackSwipe) {
    val likes by model.playback.likes.collectAsStateWithLifecycle()
    val dislikes by model.playback.dislikes.collectAsStateWithLifecycle()
    Row(verticalAlignment = Alignment.CenterVertically) {
        if (now.hasTrack) {
            Slots(
                swipe, now, Modifier.weight(1f).clipToBounds(),
                { x ->
                    translationX = x * size.width * 0.6f
                    alpha = (1 - abs(x) * 1.6f).coerceAtLeast(0f)
                },
            ) { slot, _ ->
                Column(Modifier.fillMaxWidth()) {
                    Label(slot.title, 21f, weight = FontWeight.Bold)
                    Label(slot.artist, 14.5f, Modifier.padding(top = 1.dp), Dim)
                }
            }
        } else {
            Column(Modifier.weight(1f)) {
                Label("Ничего не играет", 21f, weight = FontWeight.Bold)
                Label("Выберите трек — и он заиграет", 14.5f, color = Dim)
            }
        }
        val song = now.song?.takeIf { it.isYandex } ?: return@Row
        val disliked = song.ymId in dislikes
        IconBtn(if (disliked) Icons.Rounded.ThumbDown else Icons.Outlined.ThumbDown, "Не нравится", tint = if (disliked) Color.White else Dim) {
            model.rate(song, "dislikes")
        }
        Heart(song.ymId in likes) { model.rate(song, "likes") }
    }
}

@Composable
private fun Controls(model: MainViewModel, now: Now) {
    val shuffle by model.playback.shuffle.collectAsStateWithLifecycle()
    val repeat by model.playback.repeat.collectAsStateWithLifecycle()
    val accent = LocalAccent.current
    val short = LocalShort.current
    val own = now.place == Place.Phone
    var moving by remember { mutableStateOf<Float?>(null) }
    Column(Modifier.padding(top = 10.dp)) {
        SeekBar(
            if (now.duration > 0) (now.position / now.duration).toFloat() else 0f, "Перемотка", onMove = { moving = it },
        ) { if (now.duration > 0) model.seek(it * now.duration) }
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) {
            Label(time(moving?.let { it * now.duration } ?: now.position), 12f, color = Faint)
            Label(time(now.duration), 12f, color = Faint)
        }
        // пять равных ячеек: центры кнопок на одинаковом расстоянии, ряд ниже повторяет ту же сетку
        Row(Modifier.fillMaxWidth().padding(top = 2.dp), verticalAlignment = Alignment.CenterVertically) {
            // перемешивание и повтор — свои у этого плеера, чужих не касаются
            Cell { if (own) IconBtn(Icons.Outlined.Shuffle, "Вперемешку", tint = if (shuffle) accent else Dim, onClick = model.playback::toggleShuffle) }
            Cell { IconBtn(Icons.Outlined.SkipPrevious, "Предыдущий", size = 52.dp, glyph = 34.dp, tint = Color.White, onClick = model::previous) }
            Cell { RoundPlay(now.playing, if (short) 54.dp else 66.dp, model::toggle) }
            Cell { IconBtn(Icons.Outlined.SkipNext, "Следующий", size = 52.dp, glyph = 34.dp, tint = Color.White, onClick = model::next) }
            Cell {
                if (own) IconBtn(
                    if (repeat == Player.REPEAT_MODE_ONE) Icons.Outlined.RepeatOne else Icons.Outlined.Repeat, "Повтор",
                    tint = if (repeat == Player.REPEAT_MODE_OFF) Dim else accent, onClick = model.playback::cycleRepeat,
                )
            }
        }
    }
}

/** Таймер сна, где играет и остальное — по краям нижнего ряда */
@Composable
private fun Tools(model: MainViewModel, now: Now, open: (Page) -> Unit) {
    var places by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().padding(top = if (LocalShort.current) 2.dp else 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Cell { SleepButton(model) }
        Box(Modifier.weight(3f), contentAlignment = Alignment.Center) {
        Row(
            Modifier.widthIn(max = 200.dp).height(38.dp).clip(RoundedCornerShape(19.dp)).background(TileBack).clickable { places = true }
                .padding(horizontal = 14.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(Icons.Outlined.Speaker, "Где играет", Modifier.size(18.dp), tint = LocalAccent.current)
            Label(now.placeName, 13f, Modifier.padding(start = 7.dp), weight = FontWeight.SemiBold)
        }
        }
        Cell { MoreButton(model, now) }
    }
    if (places) PlaceSheet(model, now, open) { places = false }
}

/** Одна из пяти равных ячеек ряда кнопок — содержимое по центру, может выйти за край, если не влезает */
@Composable
private fun RowScope.Cell(content: @Composable () -> Unit) =
    Box(Modifier.weight(1f).wrapContentWidth(unbounded = true), contentAlignment = Alignment.Center) { content() }

@Composable
private fun SleepButton(model: MainViewModel) {
    val sleep by model.playback.sleep.collectAsStateWithLifecycle()
    var menu by remember { mutableStateOf(false) }
    Row(verticalAlignment = Alignment.CenterVertically) {
        IconBtn(Icons.Outlined.Bedtime, "Таймер сна", tint = if (sleep.active) LocalAccent.current else Dim) { menu = true }
        if (sleep.endsAt > 0) {
            val left = ((sleep.endsAt - SystemClock.elapsedRealtime()) / 60_000 + 1).coerceAtLeast(1)
            Label("$left мин", 12f, color = LocalAccent.current, weight = FontWeight.SemiBold)
        }
    }
    Menu(menu, { menu = false }) {
        listOf(15 to "15 минут", 30 to "30 минут", 45 to "45 минут", 60 to "1 час", 90 to "1,5 часа").forEach { (minutes, text) ->
            MenuRow("Через $text") { model.playback.sleepIn(minutes); menu = false }
        }
        MenuRow("В конце трека", on = sleep.atTrackEnd) { model.playback.sleepAtTrackEnd(); menu = false }
        if (sleep.active) MenuRow("Выключить таймер") { model.playback.sleepIn(0); menu = false }
    }
}

@Composable
private fun MoreButton(model: MainViewModel, now: Now) {
    val context = LocalContext.current
    val uri = LocalUriHandler.current
    var menu by remember { mutableStateOf(false) }
    IconBtn(Icons.Outlined.MoreHoriz, "Ещё", glyph = 26.dp) { menu = now.hasTrack }
    val song = now.song
    val link = model.link(song, now.title, now.artist)
    val openLink = { runCatching { uri.openUri(link) }; menu = false }
    if (menu && song != null) {
        SongMenu(model, song, "Открыть в Яндекс Музыке", openLink) { menu = false }
    } else {
        Menu(menu, { menu = false }) {
            MenuRow("Поделиться") { share(context, "${now.artist} — ${now.title}\n$link"); menu = false }
            MenuRow("Открыть в Яндекс Музыке", onClick = openLink)
        }
    }
}

// ---------- где играет ----------

/** Выезжает снизу: что показывать, чем управлять и что включить на Станции */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
private fun PlaceSheet(model: MainViewModel, now: Now, open: (Page) -> Unit, close: () -> Unit) {
    val station by model.station.collectAsStateWithLifecycle()
    val account by model.account.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val others = remember { model.otherPlayers() }
    val peers by model.peers.collectAsStateWithLifecycle()
    val device by model.device.collectAsStateWithLifecycle()
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = MenuBack) {
        Column(Modifier.verticalScroll(rememberScrollState()).navigationBarsPadding().padding(12.dp, 0.dp, 12.dp, 12.dp)) {
            Label("Где играет", 20f, Modifier.padding(start = 8.dp, bottom = 4.dp), weight = FontWeight.Bold)
            val pick = { place: Place -> model.place.value = place; close() }
            // перенести можно то, что играет на телефоне
            val movable = now.place == Place.Phone && now.hasTrack && now.song != null

            Group("На телефоне")
            PlaceCard(now.place == Place.Phone) {
                PlaceRow(Icons.Outlined.Smartphone, "Этот телефон", "Resonance", now.place == Place.Phone) { pick(Place.Phone) }
            }
            others.forEach { app ->
                PlaceCard(now.place == app) { PlaceRow(Icons.Outlined.MusicNote, app.title, "Другой плеер", now.place == app) { pick(app) } }
            }
            if (!model.playersAllowed) {
                PlaceCard(false) {
                    PlaceRow(Icons.Outlined.MusicNote, "Spotify и другие плееры", "Нужен доступ к уведомлениям", false) {
                        close()
                        context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                    }
                }
            }

            Group("Рядом")
            // Resonance на других устройствах: выбрали — и весь плеер управляет им; шторка остаётся — видна громкость
            val current = now.place as? Place.Device
            (peers + listOfNotNull(current?.peer?.takeIf { p -> peers.none { it.id == p.id } })).forEach { peer ->
                val on = current?.peer?.id == peer.id
                val pc = peer.kind == "pc"
                PlaceCard(on) {
                    PlaceRow(
                        if (pc) Icons.Outlined.Computer else Icons.Outlined.Smartphone, peer.name,
                        when {
                            on && device == null -> "Подключаюсь…"
                            on && device?.hasTrack == true -> listOf(device?.title, device?.artist).filter { !it.isNullOrEmpty() }.joinToString(" · ")
                            on -> "Ничего не выбрано"
                            else -> if (pc) "Компьютер" else "Телефон"
                        },
                        on,
                        trailing = if (movable) {
                            { Pill("Перенести", null) { close(); model.moveToDevice(peer) } }
                        } else null,
                    ) { model.useDevice(peer) }
                    if (on) device?.let { state -> Loudness(state.volume) { model.deviceVolume(it) } }
                }
            }

            val stationOn = now.place == Place.Station
            PlaceCard(stationOn) {
                PlaceRow(
                    Icons.Outlined.Speaker, station.label,
                    when {
                        !account.signedIn -> "Войдите в Яндекс, чтобы управлять колонкой"
                        station.connected -> "Яндекс Станция"
                        station.phase == Phase.CONNECTING -> "Подключаюсь…"
                        station.note.isNotEmpty() -> station.note
                        else -> "Ищу в домашней сети…"
                    },
                    stationOn,
                    trailing = if (station.connected && movable && now.song?.isYandex == true) {
                        { Pill("Перенести", null) { close(); model.toStation() } }
                    } else null,
                ) {
                    when {
                        !account.signedIn -> { close(); open(Page.Settings) }
                        station.connected -> model.place.value = Place.Station
                    }
                }
                if (stationOn && station.connected) {
                    FlowRow(Modifier.padding(12.dp, 2.dp, 12.dp, 4.dp), Arrangement.spacedBy(8.dp), Arrangement.spacedBy(8.dp)) {
                        Pill("Моя волна", Icons.Outlined.Sensors) { model.stationWave(MY_WAVE); close() }
                        Pill("Мне нравится", Icons.Rounded.Favorite) { model.stationPlaylist(LIKED_KIND); close() }
                        Pill("Ссылка из буфера", Icons.Outlined.Link) {
                            val clipboard = context.getSystemService(ClipboardManager::class.java)
                            model.stationLink(clipboard.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString().orEmpty())
                            close()
                        }
                    }
                    Loudness(station.volume) { model.stationVolume(it) }
                }
            }

            PlaceCard(false) {
                PlaceRow(
                    Icons.Outlined.Devices, "Другое устройство",
                    if (peers.isEmpty()) "На компьютере или телефоне включите управление по сети" else "Музыка вместе, адрес вручную",
                    false,
                ) { close(); open(Page.Devices) }
            }
        }
    }
}

@Composable
private fun Group(text: String) = Label(text, 12.5f, Modifier.padding(10.dp, 14.dp, 10.dp, 4.dp), Faint, FontWeight.SemiBold)

/** Выбранное место — карточка, в ней его громкость и кнопки */
@Composable
private fun PlaceCard(on: Boolean, content: @Composable ColumnScope.() -> Unit) = Column(
    Modifier.padding(vertical = 2.dp).fillMaxWidth().clip(RoundedCornerShape(16.dp))
        .background(if (on) TileBack else Color.Transparent).animateContentSize(),
    content = content,
)

@Composable
private fun PlaceRow(
    icon: ImageVector,
    title: String,
    note: String,
    on: Boolean,
    trailing: (@Composable () -> Unit)? = null,
    onClick: () -> Unit,
) {
    val accent = LocalAccent.current
    Row(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).clickable(onClick = onClick).padding(12.dp, 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(icon, null, Modifier.size(24.dp), tint = if (on) accent else Dim)
        Column(Modifier.weight(1f).padding(start = 14.dp, end = 8.dp)) {
            Label(title, 15f, weight = if (on) FontWeight.SemiBold else FontWeight.Normal)
            if (note.isNotEmpty()) Label(note, 12.5f, color = if (on) Dim else Faint, lines = 2)
        }
        if (on) Bars(true) else trailing?.invoke()
    }
}

/** Громкость выбранного места: тихо — полоса — громко */
@Composable
fun Loudness(value: Double, modifier: Modifier = Modifier.padding(12.dp, 0.dp, 12.dp, 10.dp), onSet: (Double) -> Unit) =
    Row(modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Icon(Icons.AutoMirrored.Outlined.VolumeDown, "Тише", Modifier.size(20.dp), tint = Dim)
        SeekBar(value.toFloat(), "Громкость", Modifier.weight(1f).padding(horizontal = 10.dp), color = Color.White) { onSet(it.toDouble()) }
        Icon(Icons.AutoMirrored.Outlined.VolumeUp, "Громче", Modifier.size(20.dp), tint = Dim)
    }

// ---------- текст и очередь ----------

@Composable
private fun Panel(tab: Int, model: MainViewModel, now: Now, art: Bitmap?, band: Color, modifier: Modifier) = Box(
    modifier.fillMaxWidth().fillMaxHeight().clip(RoundedCornerShape(18.dp)).background(if (art != null) band.copy(alpha = 0.4f) else CardBack),
    contentAlignment = Alignment.Center,
) { if (tab == WORDS) Words(model, now) else Queue(model, now) }

@Composable
private fun Queue(model: MainViewModel, now: Now) {
    val queue by model.visibleQueue.collectAsStateWithLifecycle()
    if (queue.isEmpty()) return Label("Очередь пуста", 15f, color = Dim, weight = FontWeight.SemiBold)
    val state = rememberLazyListState(if (now.place is Place.Device) 0 else model.playback.player.currentMediaItemIndex.coerceAtLeast(0))
    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(vertical = 6.dp)) {
        itemsIndexed(queue) { index, song ->
            SongRow(
                model, song, index + 1, song.key == now.key, now.playing,
                onClick = { if (song.key == now.key) model.toggle() else model.jumpTo(index, song) },
                removeLabel = "Убрать из очереди", onRemove = { model.removeQueued(index, song) },
            )
        }
    }
}

/** Звучащая строка подсвечена и сама подъезжает, нажатие по строке перематывает к ней */
@Composable
private fun Words(model: MainViewModel, now: Now) {
    LaunchedEffect(now.title, now.artist) { if (now.hasTrack) model.loadLyrics(now.artist, now.title, now.duration) }
    val lyrics by model.lyrics.collectAsStateWithLifecycle()
    val text = lyrics
    val state = rememberLazyListState()
    val line = text?.lineAt(now.position + 0.3) ?: -1
    LaunchedEffect(line) {
        // листают сами — не мешаем
        if (line < 0 || state.isScrollInProgress) return@LaunchedEffect
        val item = state.layoutInfo.visibleItemsInfo.find { it.index == line }
        if (item == null) state.animateScrollToItem((line - 2).coerceAtLeast(0))
        else state.animateScrollBy(item.offset - state.layoutInfo.viewportSize.height * 0.35f, spring(1f, 120f))
    }
    val note = when {
        !now.hasTrack -> "Включите музыку — здесь появится её текст"
        text == null -> "Ищу текст…"
        text.instrumental -> "Музыка без слов"
        !text.found -> "Текста этой песни нет"
        else -> null
    }
    if (note != null || text == null) return Label(note.orEmpty(), 15f, Modifier.padding(28.dp), Dim, FontWeight.SemiBold, 3)
    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(20.dp, 18.dp)) {
        if (text.lines.isEmpty()) item { Label(text.plain, 17f, weight = FontWeight.SemiBold, lines = Int.MAX_VALUE) }
        itemsIndexed(text.lines) { i, l ->
            val shine by animateFloatAsState(if (i == line) 1f else 0.4f, tween(300), label = "line")
            Label(
                l.text.ifEmpty { "♪" }, 21f,
                Modifier.fillMaxWidth().clickable(interactionSource = null, indication = null) { model.seek(l.at) }.graphicsLayer {
                    alpha = shine
                    transformOrigin = androidx.compose.ui.graphics.TransformOrigin(0f, 0.5f)
                    scaleX = 0.94f + shine * 0.06f
                    scaleY = scaleX
                }.padding(vertical = 7.dp),
                weight = FontWeight.Bold, lines = 4,
            )
        }
    }
}
