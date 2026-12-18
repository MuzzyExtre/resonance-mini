package com.resonance.player.ui

import android.graphics.Bitmap
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.isImeVisible
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ArrowBack
import androidx.compose.material.icons.outlined.PersonOutline
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material3.Icon
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun ResonanceScreen(model: MainViewModel = viewModel()) {
    val now by model.now.collectAsStateWithLifecycle()
    val query by model.query.collectAsStateWithLifecycle()
    val remote by model.remote.collectAsStateWithLifecycle()
    val focus = LocalFocusManager.current
    val haptic = LocalHapticFeedback.current
    val scope = rememberCoroutineScope()

    val art = lastingCover(now.cover, now.art)
    // обложки соседей — заранее, чтобы свайп показал их сразу
    coverBitmap(now.before?.coverUrl(600).orEmpty())
    coverBitmap(now.after?.coverUrl(600).orEmpty())
    val accent by animateColorAsState(remember(art) { art?.let(Covers::accent) } ?: Calm, tween(600), label = "accent")

    var opened by rememberSaveable { mutableStateOf(false) }
    val sheet = remember { Sheet(opened) }
    SideEffect { opened = sheet.opened }
    val swipe = rememberTrackSwipe(now)
    val latestSwipe by rememberUpdatedState(swipe)
    val latestNow by rememberUpdatedState(now)
    val gestures = remember(model) {
        PlayerGestures(scope, sheet, haptic, { latestSwipe }, { latestNow }) { next -> if (next) model.next() else model.previousTrack() }
    }

    fun back() {
        when {
            query.isNotEmpty() -> {
                model.search("")
                focus.clearFocus()
            }
            remote != null && model.pages.lastOrNull() == Page.Devices -> model.close()
            else -> model.pages.removeLastOrNull()
        }
    }
    val open: (Page) -> Unit = { page ->
        model.search("")
        focus.clearFocus()
        scope.launch { sheet.go(false) }
        if (model.pages.lastOrNull() != page) model.pages.add(page)
    }

    MaterialTheme(colorScheme = Scheme) {
        BoxWithConstraints(Modifier.fillMaxSize()) {
            // широкое окно — две панели, как на ПК; низкое — телефон лежит на боку
            val wide = maxWidth >= 600.dp
            val short = maxHeight < 480.dp
            val sideways = maxWidth > maxHeight
            // рамки-панели — только на планшете: на телефоне их скругления спорят с углами экрана и вырезом камеры
            val plates = LocalConfiguration.current.smallestScreenWidthDp >= 600
            sheet.span = with(LocalDensity.current) { maxHeight.toPx() * 0.75f }
            if (short) HideStatusBar()

            CompositionLocalProvider(LocalContentColor provides Color.White, LocalAccent provides accent, LocalShort provides short, LocalPlates provides plates) {
                Backdrop(art)
                BackHandler(enabled = query.isNotEmpty() || model.pages.isNotEmpty(), onBack = ::back)

                val top = @Composable {
                    Box(Modifier.padding(horizontal = if (plates) 0.dp else 8.dp)) { TopRow(model, query, ::back) { open(Page.Settings) } }
                }
                // на телефоне фон идёт под системные полосы и вырез, а текст и кнопки — в безопасной зоне
                val frame = if (plates) {
                    Modifier.fillMaxSize().safeDrawingPadding().padding(8.dp, 0.dp, 8.dp, 6.dp)
                } else {
                    Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
                        .imePadding()
                }
                Column(frame) {
                    if (wide) {
                        Row(Modifier.weight(1f).padding(top = if (plates) 6.dp else 0.dp), Arrangement.spacedBy(if (plates) 8.dp else 0.dp)) {
                            Column(Modifier.width(if (short) 272.dp else 320.dp).fillMaxHeight()) {
                                top()
                                Box(Modifier.weight(1f).fillMaxWidth().panel()) { Home(model, side = true, open) }
                            }
                            if (!plates) Box(Modifier.width(1.dp).fillMaxHeight().background(Line))
                            Box(Modifier.weight(1f).fillMaxHeight().panel()) { Pages(model, query, now, remote, Page.Songs(Source.All), open) }
                        }
                    } else {
                        top()
                        Box(Modifier.weight(1f).fillMaxWidth().panel()) { Pages(model, query, now, remote, null, open) }
                    }
                    // с клавиатурой места мало — полосу прячем
                    AnimatedVisibility(!WindowInsets.isImeVisible, enter = expandVertically() + fadeIn(), exit = shrinkVertically() + fadeOut()) {
                        Bar(model, now, art, sheet, swipe, gestures, plates) { scope.launch { sheet.go(true) } }
                    }
                }

                val visible by remember { derivedStateOf { sheet.opened || sheet.progress.value > 0f } }
                if (visible) {
                    PredictiveBackHandler(enabled = sheet.opened) { events ->
                        try {
                            events.collect { sheet.progress.snapTo(1f - it.progress * 0.3f) }
                            scope.launch { sheet.go(false) }
                        } catch (e: CancellationException) {
                            scope.launch { sheet.go(true) }
                            throw e
                        }
                    }
                    Box(Modifier.fillMaxSize().graphicsLayer { alpha = (sheet.progress.value * 1.6f).coerceAtMost(1f) }) { Backdrop(art) }
                    NowPlaying(model, now, art, sheet, swipe, gestures, sideways, open) { scope.launch { sheet.go(false) } }
                }
                Toast(model, Modifier.align(Alignment.BottomCenter))
            }
        }
    }
}

/** Телефон на боку: строка состояния съедает и без того малую высоту */
@Composable
private fun HideStatusBar() {
    val window = LocalActivity.current?.window ?: return
    DisposableEffect(window) {
        val bars = WindowCompat.getInsetsController(window, window.decorView)
        bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        bars.hide(WindowInsetsCompat.Type.statusBars())
        onDispose { bars.show(WindowInsetsCompat.Type.statusBars()) }
    }
}

@Composable
private fun TopRow(model: MainViewModel, query: String, back: () -> Unit, settings: () -> Unit) {
    val account by model.account.collectAsStateWithLifecycle()
    Row(Modifier.fillMaxWidth().height(54.dp), verticalAlignment = Alignment.CenterVertically) {
        AnimatedVisibility(query.isNotEmpty() || model.pages.isNotEmpty()) {
            IconBtn(Icons.AutoMirrored.Outlined.ArrowBack, "Назад", tint = Color.White, onClick = back)
        }
        Field(query, "Что хотите послушать?", Modifier.weight(1f).padding(horizontal = 2.dp), Icons.Outlined.Search, onChange = model::search)
        Box(
            Modifier.padding(start = 6.dp).size(42.dp).clip(CircleShape).background(Color(0x2AFFFFFF)).clickable(onClick = settings)
                .semantics { contentDescription = "Аккаунт и настройки" },
            contentAlignment = Alignment.Center,
        ) {
            if (account.login.isNotEmpty()) Label(account.login.take(1).uppercase(), 16f, weight = FontWeight.Bold)
            else Icon(Icons.Outlined.PersonOutline, null, Modifier.size(21.dp))
        }
    }
}

/** Разделы сменяются сдвигом: вглубь — справа, назад — слева */
@Composable
private fun Pages(model: MainViewModel, query: String, now: Now, remote: Remote?, home: Page?, open: (Page) -> Unit) {
    val holder = rememberSaveableStateHolder()
    val depth = model.pages.size
    var was by remember { mutableIntStateOf(depth) }
    val forward = depth >= was
    SideEffect { was = depth }
    val target = if (query.isNotBlank()) null to true else (model.pages.lastOrNull() ?: home) to false
    AnimatedContent(
        target, Modifier.fillMaxSize(),
        transitionSpec = {
            val side = if (targetState.second || initialState.second) 0 else if (forward) 1 else -1
            (slideInHorizontally(tween(300)) { side * it / 5 } + fadeIn(tween(260))) togetherWith
                (slideOutHorizontally(tween(260)) { -side * it / 8 } + fadeOut(tween(160)))
        },
        label = "page",
    ) { (page, searching) ->
        if (searching) {
            Search(model, query, now, open)
        } else {
            holder.SaveableStateProvider(page?.toString() ?: "home") {
                when (page) {
                    null -> Home(model, side = false, open)
                    is Page.Songs -> SongList(model, page.source, now)
                    Page.Folders -> Folders(model, open)
                    Page.Waves -> Waves(model)
                    Page.Settings -> Settings(model)
                    Page.Devices -> if (remote != null) RemoteControl(model, remote) else Devices(model)
                }
            }
        }
    }
}

/** Нижняя полоса: вбок — другой трек, вверх — раскрыть плеер */
@Composable
private fun Bar(
    model: MainViewModel,
    now: Now,
    art: Bitmap?,
    sheet: Sheet,
    swipe: TrackSwipe,
    gestures: PlayerGestures,
    plates: Boolean,
    onOpen: () -> Unit,
) {
    val likes by model.playback.likes.collectAsStateWithLifecycle()
    val accent = LocalAccent.current
    val progress = if (now.duration > 0) (now.position / now.duration).toFloat().coerceIn(0f, 1f) else 0f
    // на телефоне полоса прилегает к нижнему краю и уходит под системную навигацию, без своих углов
    val frame = if (plates) {
        Modifier.padding(top = 8.dp).fillMaxWidth().plate()
    } else {
        Modifier.fillMaxWidth().background(Brush.verticalGradient(listOf(Color(0x8C101217), Color(0xE00B0D11))))
    }
    Column(
        frame.playerGestures(gestures).clickable(onClickLabel = "Открыть плеер", onClick = onOpen)
            .padding(start = if (plates) 9.dp else 0.dp, end = if (plates) 8.dp else 0.dp, top = if (plates) 8.dp else 0.dp)
    ) {
        if (!plates) {
            Box(Modifier.fillMaxWidth().height(2.dp).background(Color(0x1FFFFFFF))) {
                Box(Modifier.fillMaxWidth(progress).height(2.dp).background(accent))
            }
        }
        Row(
            Modifier.padding(horizontal = if (plates) 0.dp else 12.dp, vertical = if (plates) 0.dp else if (LocalShort.current) 4.dp else 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                Modifier.size(BarCover).place { sheet.small = it }
                    // пока плеер раскрыт, эта обложка «улетела» в него
                    .graphicsLayer { alpha = if (sheet.progress.value > 0f && sheet.coverShown) 0f else 1f }
            ) {
                Art(art, Modifier.then(if (art != null) Modifier.glow(accent, 12.dp, 12.dp) else Modifier).fillMaxSize(), 12.dp)
            }
            Box(Modifier.weight(1f).padding(start = 12.dp, end = 4.dp).clipToBounds()) {
                if (now.hasTrack) {
                    Slots(
                        swipe, now, Modifier.fillMaxWidth(),
                        { x ->
                            translationX = x * size.width
                            alpha = (1 - abs(x) * 1.2f).coerceAtLeast(0f)
                        },
                    ) { slot, _ ->
                        Column(Modifier.fillMaxWidth()) {
                            Label(slot.title, 14.5f, weight = FontWeight.SemiBold)
                            Row {
                                if (now.place != Place.Phone) Label("${now.placeName} · ", 12.5f, color = accent, weight = FontWeight.SemiBold)
                                Label(slot.artist, 12.5f, color = Dim)
                            }
                        }
                    }
                } else {
                    Column {
                        Label("Ничего не играет", 14.5f, weight = FontWeight.SemiBold)
                        Label("Выберите трек — и он заиграет", 12.5f, color = Dim)
                    }
                }
            }
            val song = now.song
            if (song != null && song.isYandex) Heart(song.ymId in likes, 42.dp, 21.dp) { model.rate(song, "likes") }
            RoundPlay(now.playing, 42.dp, model::toggle)
        }
        if (!plates) Spacer(Modifier.navigationBarsPadding())
        else Box(Modifier.fillMaxWidth().padding(top = 7.dp, bottom = 6.dp).height(3.dp).clip(RoundedCornerShape(2.dp)).background(Color(0x24FFFFFF))) {
            Box(Modifier.fillMaxWidth(progress).height(3.dp).clip(RoundedCornerShape(2.dp)).background(accent))
        }
    }
}

@Composable
private fun Toast(model: MainViewModel, modifier: Modifier) {
    val message by model.messages.collectAsStateWithLifecycle()
    var text by remember { mutableStateOf("") }
    LaunchedEffect(message) {
        text = message ?: return@LaunchedEffect
        delay(2600)
        model.messages.value = null
    }
    AnimatedVisibility(
        message != null, modifier.safeDrawingPadding().padding(bottom = 92.dp),
        slideInVertically { it } + fadeIn(), slideOutVertically { it } + fadeOut(),
    ) {
        val shape = RoundedCornerShape(14.dp)
        Row(
            Modifier.padding(horizontal = 24.dp).clip(shape).background(Color(0xEB121419)).border(1.dp, Color(0x2EFFFFFF), shape)
                .semantics { liveRegion = LiveRegionMode.Polite }.padding(horizontal = 18.dp, vertical = 11.dp),
            horizontalArrangement = Arrangement.Center,
        ) { Label(text, 13.5f, weight = FontWeight.SemiBold, lines = 3) }
    }
}
