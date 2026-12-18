package com.resonance.player.ui

import android.graphics.Bitmap
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.spring
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.material.icons.outlined.FavoriteBorder
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material3.ripple
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.MusicNote
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.Paint
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/*
 * Оформление плеера на ПК (src/player/PlayerWindow.cs, src/Ui.cs): размытые цвета обложки под затемнением,
 * поверх — стеклянные панели, плоские цветные плитки, белая круглая «играть», акцент из обложки.
 */
val Ink = Color(0xFF12141A)
val Dim = Color(0xB8FFFFFF)
val Faint = Color(0x80FFFFFF)
val Line = Color(0x1FFFFFFF)
val CardBack = Color(0x14FFFFFF)
val TileBack = Color(0x1FFFFFFF)
val MenuBack = Color(0xFF1C1E25)
val Calm = Color(0xFF9AD8FF)
val Love = Color(0xFFFF4D6D)

val AllColor = Color(0xFF456CD8)
val QueueColor = Color(0xFF2F9E83)
val FolderColor = Color(0xFFC88E2A)
val SavedColor = Color(0xFF1FA3C4)
val YouTubeColor = Color(0xFFD9303E)
val DevicesColor = Color(0xFF5A5F78)
val ListColor = Color(0xFF8E5BD6)
val WaveColor = Color(0xFFF2B12C)
val LikedColor = Color(0xFFE54B6A)
val YmColor = Color(0xFFB88A1E)

/** Цвет «включено» и того, что играет */
val LocalAccent = compositionLocalOf { Calm }

/** Телефон положили набок: высоты мало, шапки ниже */
val LocalShort = compositionLocalOf { false }

/** Стеклянные панели с рамкой, как на ПК, — только на планшете */
val LocalPlates = compositionLocalOf { false }

/** Панель на планшете; на телефоне — просто место без рамки */
fun Modifier.panel(): Modifier = composed { if (LocalPlates.current) plate() else this }

val Scheme = darkColorScheme(
    primary = Color.White,
    onPrimary = Ink,
    background = Ink,
    onBackground = Color.White,
    surface = Color(0xFF1C1E25),
    onSurface = Color.White,
    onSurfaceVariant = Dim,
    surfaceContainer = Color(0xFF1C1E25),
    surfaceContainerHigh = Color(0xFF1C1E25),
    surfaceContainerHighest = Color(0xFF2B2E38),
    outline = Color(0x55FFFFFF),
    error = Color(0xFFFF8A80),
)

fun deep(c: Color, k: Float) = Color(c.red * k, c.green * k, c.blue * k)

// ---------- стекло ----------

private val Edge = Brush.linearGradient(0f to Color(0x3AFFFFFF), 0.5f to Color(0x12FFFFFF), 1f to Color(0x1EFFFFFF))

/** Стеклянная панель: чуть светлее фона, край сверху слева светлее, как блик */
fun Modifier.plate(radius: Dp = 20.dp): Modifier = RoundedCornerShape(radius).let {
    clip(it).background(Color(0x0EFFFFFF)).border(1.dp, Edge, it)
}

fun Modifier.card(): Modifier = RoundedCornerShape(16.dp).let { clip(it).background(CardBack).border(1.dp, CardBack, it) }

/** Свечение вокруг плитки или обложки */
fun Modifier.glow(color: Color, corner: Dp, blur: Dp, alpha: Float = 0.75f): Modifier = drawBehind {
    drawIntoCanvas { canvas ->
        val paint = Paint().apply { this.color = color.copy(alpha = 1f) }
        paint.asFrameworkPaint().setShadowLayer(blur.toPx(), 0f, 0f, color.copy(alpha = alpha).toArgb())
        canvas.drawRoundRect(1f, 1f, size.width - 1, size.height - 1, corner.toPx(), corner.toPx(), paint)
    }
}

/** Список мягко тает у края, за которым ещё что-то есть */
fun Modifier.soften(up: () -> Boolean, down: () -> Boolean): Modifier =
    graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
        drawContent()
        val k = (28.dp.toPx() / size.height).coerceAtMost(0.5f)
        drawRect(
            Brush.verticalGradient(
                0f to if (up()) Color.Transparent else Color.Black, k to Color.Black,
                1 - k to Color.Black, 1f to if (down()) Color.Transparent else Color.Black,
            ),
            blendMode = BlendMode.DstIn,
        )
    }

fun Modifier.soften(state: LazyListState): Modifier = soften({ state.canScrollBackward }, { state.canScrollForward })

/** Под всем окном: цветные пятна, поверх них — размытая обложка и затемнение */
@Composable
fun Backdrop(art: Bitmap?) {
    // отдельным слоем: полоса времени движется, а фон заново не рисуется
    Box(Modifier.fillMaxSize().graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.background(Ink)) {
        Canvas(Modifier.fillMaxSize()) {
            drawRect(Brush.linearGradient(listOf(Color(0xFF1B2A5C), Color(0xFF3A1C4A))))
            fun spot(color: Long, x: Float, y: Float, r: Float) {
                val center = Offset(size.width * x, size.height * y)
                drawRect(Brush.radialGradient(listOf(Color(color).copy(alpha = 0.75f), Color.Transparent), center, size.height * r))
            }
            spot(0xFF2E7DD1, 0.05f, 0.08f, 0.42f)
            spot(0xFF1FA88E, 0.75f, 0.42f, 0.28f)
            spot(0xFFC24E8E, 0.95f, 0.92f, 0.45f)
        }
        Crossfade(art, animationSpec = tween(900), label = "wash") { picture ->
            if (picture != null) {
                val soft = remember(picture) { Covers.soften(picture).asImageBitmap() }
                Image(
                    soft, null, Modifier.fillMaxSize().graphicsLayer { alpha = 0.72f },
                    contentScale = ContentScale.Crop, filterQuality = FilterQuality.High,
                )
            }
        }
        Box(Modifier.fillMaxSize().background(Brush.linearGradient(listOf(Color(0x7A12141A), Color(0xB80C0E12)))))
    }
}

// ---------- мелкие части ----------

@Composable
fun Label(
    text: String,
    size: Float,
    modifier: Modifier = Modifier,
    color: Color = Color.White,
    weight: FontWeight = FontWeight.Normal,
    lines: Int = 1,
) = Text(
    text, modifier, color = color, fontSize = size.sp, lineHeight = (size * 1.3f).sp, letterSpacing = 0.sp, fontWeight = weight,
    maxLines = lines, overflow = TextOverflow.Ellipsis,
)

@Composable
fun Paragraph(text: String, modifier: Modifier = Modifier, color: Color = Dim) = Label(text, 13.5f, modifier, color, lines = 20)

@Composable
fun IconBtn(
    icon: ImageVector,
    label: String,
    modifier: Modifier = Modifier,
    size: Dp = 44.dp,
    glyph: Dp = 22.dp,
    tint: Color = Dim,
    onClick: () -> Unit,
) {
    val source = remember { MutableInteractionSource() }
    Box(
        modifier.size(size).bounce(source).clip(CircleShape).clickable(source, ripple(), role = Role.Button, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Icon(icon, label, Modifier.size(glyph), tint = tint) }
}

/** Сердце подпрыгивает, когда лайк поставлен */
@Composable
fun Heart(liked: Boolean, size: Dp = 44.dp, glyph: Dp = 24.dp, onClick: () -> Unit) {
    val pop = remember { Animatable(1f) }
    var was by remember { mutableStateOf(liked) }
    LaunchedEffect(liked) {
        if (liked && !was) {
            pop.snapTo(0.5f)
            pop.animateTo(1f, spring(0.35f, 420f))
        }
        was = liked
    }
    IconBtn(
        if (liked) Icons.Rounded.Favorite else Icons.Outlined.FavoriteBorder, "Мне нравится",
        Modifier.graphicsLayer { scaleX = pop.value; scaleY = pop.value }, size, glyph, if (liked) Love else Dim, onClick,
    )
}

@Composable
fun RoundPlay(playing: Boolean, size: Dp, onClick: () -> Unit) {
    val source = remember { MutableInteractionSource() }
    Box(
        Modifier.size(size).bounce(source).clip(CircleShape).background(Color.White)
            .clickable(source, ripple(color = Ink), role = Role.Button, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        AnimatedContent(
            playing, transitionSpec = { (scaleIn(tween(180), 0.5f) + fadeIn(tween(180))) togetherWith (scaleOut(tween(120), 0.5f) + fadeOut(tween(120))) },
            label = "play",
        ) { on ->
            Icon(
                if (on) Icons.Rounded.Pause else Icons.Rounded.PlayArrow, if (on) "Пауза" else "Играть",
                Modifier.size(size * 0.58f), tint = Ink,
            )
        }
    }
}

@Composable
fun Pill(text: String, icon: ImageVector?, modifier: Modifier = Modifier, primary: Boolean = false, onClick: () -> Unit) {
    val shape = RoundedCornerShape(19.dp)
    val color = if (primary) Ink else Color.White
    Row(
        modifier.height(38.dp).clip(shape).background(if (primary) Color.White else Color(0x1AFFFFFF))
            .border(1.dp, if (primary) Color.Transparent else Color(0x2EFFFFFF), shape)
            .clickable(role = Role.Button, onClick = onClick).padding(horizontal = 15.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (icon != null) Icon(icon, null, Modifier.padding(end = 8.dp).size(17.dp), tint = color)
        Label(text, 13.5f, color = color, weight = FontWeight.SemiBold)
    }
}

@Composable
fun Chip(text: String, on: Boolean, onClick: () -> Unit) = Box(
    Modifier.height(34.dp).clip(RoundedCornerShape(17.dp)).background(if (on) Color.White else TileBack)
        .clickable(role = Role.Tab, onClick = onClick).padding(horizontal = 14.dp),
    contentAlignment = Alignment.Center,
) { Label(text, 13f, color = if (on) Ink else Color.White, weight = FontWeight.SemiBold) }

/** Тонкая полоса перемотки и громкости: 0..1. onMove — пока тянут (null — отпустили), onSeek — куда перемотать */
@Composable
fun SeekBar(
    value: Float,
    label: String,
    modifier: Modifier = Modifier,
    color: Color = LocalAccent.current,
    onMove: (Float?) -> Unit = {},
    onSeek: (Float) -> Unit,
) {
    var drag by remember { mutableFloatStateOf(-1f) }
    val seek by rememberUpdatedState(onSeek)
    val move by rememberUpdatedState(onMove)
    val shown = (if (drag >= 0) drag else value).coerceIn(0f, 1f)
    Canvas(
        modifier.fillMaxWidth().height(32.dp)
            .semantics {
                contentDescription = label
                progressBarRangeInfo = ProgressBarRangeInfo(shown, 0f..1f)
                setProgress { seek(it.coerceIn(0f, 1f)); true }
            }
            .pointerInput(Unit) { detectTapGestures { seek((it.x / size.width).coerceIn(0f, 1f)) } }
            .pointerInput(Unit) {
                val done = {
                    drag = -1f
                    move(null)
                }
                detectHorizontalDragGestures(
                    onDragStart = { drag = (it.x / size.width).coerceIn(0f, 1f) },
                    onDragEnd = { seek(drag); done() },
                    onDragCancel = { done() },
                ) { change, _ ->
                    change.consume()
                    drag = (change.position.x / size.width).coerceIn(0f, 1f)
                    move(drag)
                }
            }
    ) {
        val h = 4.dp.toPx()
        val top = (size.height - h) / 2
        val round = CornerRadius(h / 2)
        drawRoundRect(Color(0x33FFFFFF), Offset(0f, top), Size(size.width, h), round)
        drawRoundRect(color, Offset(0f, top), Size(size.width * shown, h), round)
        val r = (if (drag >= 0) 8.dp else 5.dp).toPx()
        drawCircle(Color.White, r, Offset((size.width * shown).coerceIn(r, size.width - r), size.height / 2))
    }
}

/** Квадратик раздела: плоский цвет и значок, у плейлиста Яндекса — обложка */
@Composable
fun Tile(icon: ImageVector, color: Color, size: Dp, corner: Dp, cover: String = "", modifier: Modifier = Modifier) {
    val picture = coverBitmap(cover)
    Box(modifier.size(size).clip(RoundedCornerShape(corner)).background(color), contentAlignment = Alignment.Center) {
        if (picture != null) {
            Image(picture.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        } else {
            Icon(icon, null, Modifier.size(size * 0.42f), tint = Color.White)
        }
    }
}

@Composable
fun Art(picture: Bitmap?, modifier: Modifier, corner: Dp, glyph: Dp = 20.dp) =
    Box(modifier.clip(RoundedCornerShape(corner)).background(TileBack), contentAlignment = Alignment.Center) {
        if (picture != null) {
            Image(picture.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        } else {
            Icon(Icons.Outlined.MusicNote, null, Modifier.size(glyph), tint = Faint)
        }
    }

@Composable
fun Cover(url: String, modifier: Modifier, corner: Dp = 8.dp) = Art(coverBitmap(url, 150), modifier, corner)

/** Столбики вместо номера у того, что играет */
@Composable
fun Bars(playing: Boolean) {
    val color = LocalAccent.current
    val move = rememberInfiniteTransition(label = "bars")
    val heights = listOf(420, 560, 490).map { ms ->
        move.animateFloat(0.3f, 1f, infiniteRepeatable(tween(ms), RepeatMode.Reverse), label = "bar")
    }
    Canvas(Modifier.size(14.dp)) {
        heights.forEachIndexed { i, h ->
            val k = if (playing) h.value else 0.45f
            val w = size.width / 5
            drawRect(color, Offset(i * w * 2, size.height * (1 - k)), Size(w, size.height * k))
        }
    }
}

@Composable
fun Field(
    value: String,
    hint: String,
    modifier: Modifier = Modifier,
    icon: ImageVector? = null,
    keyboard: KeyboardType = KeyboardType.Text,
    onChange: (String) -> Unit,
) {
    val shape = RoundedCornerShape(21.dp)
    BasicTextField(
        value, onChange, modifier.height(42.dp), singleLine = true,
        textStyle = TextStyle(Color.White, 14.5.sp), cursorBrush = SolidColor(Color.White),
        keyboardOptions = KeyboardOptions(keyboardType = keyboard),
        decorationBox = { inner ->
            Row(
                Modifier.fillMaxWidth().clip(shape).background(Color(0x18FFFFFF)).border(1.dp, Color(0x22FFFFFF), shape)
                    .padding(start = 15.dp, end = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (icon != null) Icon(icon, null, Modifier.padding(end = 10.dp).size(18.dp), tint = Dim)
                Box(Modifier.weight(1f)) {
                    if (value.isEmpty()) Label(hint, 14.5f, color = Faint)
                    inner()
                }
                if (value.isNotEmpty()) IconBtn(Icons.Outlined.Close, "Очистить", size = 34.dp, glyph = 16.dp) { onChange("") }
            }
        },
    )
}

@Composable
fun Menu(open: Boolean, close: () -> Unit, content: @Composable ColumnScope.() -> Unit) = DropdownMenu(
    open, close, shape = RoundedCornerShape(14.dp), containerColor = MenuBack, border = BorderStroke(1.dp, Color(0x2EFFFFFF)),
    content = content,
)

@Composable
fun MenuRow(text: String, note: String = "", on: Boolean = false, onClick: () -> Unit) = DropdownMenuItem(
    text = {
        Column {
            Label(text, 14.5f, color = if (on) LocalAccent.current else Color.White, weight = if (on) FontWeight.SemiBold else FontWeight.Normal)
            if (note.isNotEmpty()) Label(note, 12f, color = Faint, lines = 2)
        }
    },
    onClick = onClick, modifier = Modifier.width(260.dp),
)

// ---------- слова ----------

fun time(seconds: Double): String {
    val s = seconds.toInt().coerceAtLeast(0)
    return "%d:%02d".format(s / 60, s % 60)
}

fun plural(n: Int, one: String, few: String, many: String): String = "$n " + when {
    n % 100 in 11..14 -> many
    n % 10 == 1 -> one
    n % 10 in 2..4 -> few
    else -> many
}

fun count(n: Int) = plural(n, "трек", "трека", "треков")

fun long(seconds: Double): String {
    val minutes = (seconds / 60).toInt()
    return if (minutes < 60) "$minutes мин" else "${minutes / 60} ч ${minutes % 60} мин"
}
