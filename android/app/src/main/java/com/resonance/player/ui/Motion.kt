package com.resonance.player.ui

import android.graphics.Bitmap
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.interaction.InteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Box
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.GraphicsLayerScope
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.util.VelocityTracker
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.toSize
import com.resonance.player.data.Song
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs

private val SwipeSpring = spring<Float>(dampingRatio = 0.82f, stiffness = 320f, visibilityThreshold = 0.0005f)
private val SheetSpring = spring<Float>(dampingRatio = 0.86f, stiffness = 300f, visibilityThreshold = 0.0005f)

// ---------- смена трека ----------

/** То, что едет под пальцем: трек слева, текущий или справа */
data class Slot(val title: String = "", val artist: String = "", val cover: String = "", val art: Bitmap? = null)

private fun Now.slot() = Slot(title, artist, cover, art)
private fun Song.slot() = Slot(title, artist, coverUrl(600))

/**
 * Сдвиг для одного трека: 0 — по центру, -1 — уехал влево, на его месте следующий.
 * Трек сменился — создаётся новый сдвиг, продолжающий движение старого с той же точки и скоростью.
 */
class TrackSwipe(start: Float, private val velocity: Float, private var from: Slot?, private val fromIndex: Int) {
    val offset = Animatable(start)

    /** Куда уже попросили переключить: 1 — следующий, -1 — предыдущий */
    var pending = 0

    suspend fun settle() {
        if (offset.value != 0f) offset.animateTo(0f, SwipeSpring, velocity)
        from = null
    }

    fun slot(index: Int, now: Now): Slot? {
        if (index == 0) return now.slot()
        if (index == fromIndex) from?.let { return it }
        val song = if (index < 0) now.before else now.after
        // у Станции и чужих плееров соседей не знаем, но переключать можно
        return song?.slot() ?: if (now.place == Place.Phone) null else Slot()
    }
}

private class SwipeMemory(var now: Now? = null, var swipe: TrackSwipe? = null)

@Composable
fun rememberTrackSwipe(now: Now): TrackSwipe {
    val memory = remember { SwipeMemory() }
    val swipe = remember(now.place, now.key) {
        val was = memory.now
        val old = memory.swipe
        if (was == null || old == null || was.place != now.place || !was.hasTrack || !now.hasTrack) {
            TrackSwipe(0f, 0f, null, 0)
        } else {
            val direction = when {
                old.pending != 0 -> old.pending
                now.key == was.before?.key && now.key != was.after?.key -> -1
                else -> 1
            }
            Snapshot.withoutReadObservation {
                TrackSwipe((direction + old.offset.value).coerceIn(-1f, 1f), old.offset.velocity, was.slot(), -direction)
            }
        }
    }
    SideEffect {
        memory.now = now
        memory.swipe = swipe
    }
    LaunchedEffect(swipe) { swipe.settle() }
    return swipe
}

/** Три места рядом: соседние видны, только пока едут */
@Composable
fun Slots(
    swipe: TrackSwipe,
    now: Now,
    modifier: Modifier = Modifier,
    transform: GraphicsLayerScope.(Float) -> Unit,
    content: @Composable (slot: Slot, current: Boolean) -> Unit,
) {
    val moving by remember(swipe) { derivedStateOf { swipe.offset.value != 0f } }
    Box(modifier) {
        for (index in intArrayOf(-1, 1, 0)) {
            if (index != 0 && !moving) continue
            val slot = swipe.slot(index, now) ?: continue
            key(index) {
                Box(Modifier.graphicsLayer { transform(index + swipe.offset.value) }) { content(slot, index == 0) }
            }
        }
    }
}

// ---------- раскрытие плеера ----------

/** Экран плеера: 0 — свёрнут в нижнюю полосу, 1 — открыт */
class Sheet(open: Boolean) {
    val progress = Animatable(if (open) 1f else 0f).apply { updateBounds(0f, 1f) }
    var opened by mutableStateOf(open)
        private set

    /** Высота, за которую палец раскрывает экран целиком */
    var span = 1f

    /** Где лежит маленькая обложка и где большая — между ними она и летит */
    var small by mutableStateOf(Rect.Zero)
    var big by mutableStateOf(Rect.Zero)

    /** Показана ли большая обложка (а не текст или очередь) */
    var coverShown by mutableStateOf(true)

    suspend fun drag(dy: Float) = progress.snapTo((progress.value - dy / span).coerceIn(0f, 1f))

    suspend fun release(velocity: Float) = go(
        when {
            velocity < -700 -> true
            velocity > 700 -> false
            else -> progress.value > 0.5f
        },
        -velocity / span,
    )

    suspend fun go(open: Boolean, velocity: Float = 0f) {
        opened = open
        progress.animateTo(if (open) 1f else 0f, SheetSpring, velocity)
    }
}

fun mix(a: Float, b: Float, k: Float) = a + (b - a) * k

/** Запомнить место на экране — без учёта собственных преобразований */
fun Modifier.place(report: (Rect) -> Unit): Modifier =
    onGloballyPositioned { report(Rect(it.positionInRoot(), it.size.toSize())) }

/** Большая обложка летит от места маленькой к своему */
fun Modifier.morph(sheet: Sheet): Modifier = graphicsLayer {
    val p = sheet.progress.value
    if (p >= 1f) return@graphicsLayer
    if (sheet.big.width <= 0f || sheet.small.width <= 0f) {
        alpha = p
        return@graphicsLayer
    }
    val scale = mix(sheet.small.width / sheet.big.width, 1f, p)
    scaleX = scale
    scaleY = scale
    transformOrigin = androidx.compose.ui.graphics.TransformOrigin(0f, 0f)
    translationX = mix(sheet.small.left - sheet.big.left, 0f, p)
    translationY = mix(sheet.small.top - sheet.big.top, 0f, p)
}

/** Остальное на экране плеера проступает и поднимается следом за обложкой */
fun Modifier.rise(sheet: Sheet, distance: Float = 48f): Modifier = graphicsLayer {
    val p = sheet.progress.value
    alpha = ((p - 0.3f) / 0.7f).coerceIn(0f, 1f)
    translationY = (1 - p) * distance * density
}

// ---------- жесты ----------

/** Вбок — трек, вверх и вниз — раскрыть и свернуть плеер. Направление выбирается в начале движения. */
class PlayerGestures(
    private val scope: CoroutineScope,
    private val sheet: Sheet,
    private val haptic: HapticFeedback,
    private val swipe: () -> TrackSwipe,
    private val now: () -> Now,
    private val switch: (next: Boolean) -> Unit,
) {
    private fun can(direction: Int): Boolean {
        val n = now()
        return n.hasTrack && (n.place != Place.Phone || (if (direction > 0) n.after else n.before) != null)
    }

    fun track(dx: Float) {
        val s = swipe()
        // дальше ехать некуда — тянется туго
        val free = can(if (s.offset.value + dx < 0) 1 else -1)
        scope.launch { s.offset.snapTo((s.offset.value + if (free) dx else dx * 0.2f).coerceIn(-1f, 1f)) }
    }

    fun releaseTrack(velocity: Float) {
        val s = swipe()
        val end = s.offset.value + velocity * 0.15f
        val direction = when {
            end < -0.25f && can(1) -> 1
            end > 0.25f && can(-1) -> -1
            else -> 0
        }
        if (direction != 0) {
            s.pending = direction
            haptic.performHapticFeedback(HapticFeedbackType.GestureThresholdActivate)
            switch(direction > 0)
        }
        scope.launch {
            s.offset.animateTo(-direction.toFloat(), SwipeSpring, velocity)
            if (direction != 0) {
                // трек так и не сменился (колонка не ответила) — возвращаем на место
                delay(3000)
                s.pending = 0
                s.offset.animateTo(0f, SwipeSpring)
            }
        }
    }

    fun sheet(dy: Float) {
        scope.launch { sheet.drag(dy) }
    }

    fun releaseSheet(velocity: Float) {
        scope.launch { sheet.release(velocity) }
    }
}

/** width — какой путь пальца считать за целый трек */
fun Modifier.playerGestures(gestures: PlayerGestures, width: () -> Float = { 0f }): Modifier = pointerInput(gestures) {
    val tracker = VelocityTracker()
    var horizontal: Boolean? = null
    fun span() = width().takeIf { it > 0 } ?: size.width.toFloat()
    fun release(x: Float, y: Float) {
        when (horizontal) {
            true -> gestures.releaseTrack(x / span())
            false -> gestures.releaseSheet(y)
            null -> {}
        }
        horizontal = null
    }
    detectDragGestures(
        onDragStart = {
            horizontal = null
            tracker.resetTracking()
        },
        onDragEnd = { tracker.calculateVelocity().let { release(it.x, it.y) } },
        onDragCancel = { release(0f, 0f) },
    ) { change, amount ->
        tracker.addPosition(change.uptimeMillis, change.position)
        change.consume()
        val side = horizontal ?: (abs(amount.x) > abs(amount.y)).also { horizontal = it }
        if (side) gestures.track(amount.x / span()) else gestures.sheet(amount.y)
    }
}

/** Кнопка слегка проседает под пальцем */
fun Modifier.bounce(source: InteractionSource): Modifier = composed {
    val pressed by source.collectIsPressedAsState()
    val scale by animateFloatAsState(
        if (pressed) 0.86f else 1f, spring(Spring.DampingRatioMediumBouncy, Spring.StiffnessMedium), label = "press",
    )
    graphicsLayer {
        scaleX = scale
        scaleY = scale
    }
}

val BarCover = 48.dp
