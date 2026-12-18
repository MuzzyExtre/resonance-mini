package com.resonance.player.ui

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.util.LruCache
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL

/** Обложки: свои — из самого файла, Яндекса — с его серверов */
object Covers {
    private val cache = object : LruCache<String, Bitmap>(32 * 1024 * 1024) {
        override fun sizeOf(key: String, value: Bitmap) = value.byteCount
    }

    /** Треки без обложки — чтобы не искать её в файле снова */
    private val bare: MutableSet<String> = java.util.Collections.synchronizedSet(HashSet())

    fun cached(url: String, size: Int): Bitmap? = cache.get("$size|$url")

    /** Искать больше нечего: картинка есть или её точно нет */
    fun settled(url: String, size: Int) = url.isEmpty() || url in bare || cached(url, size) != null

    /** size — какой ширины хватит, в пикселях */
    fun load(context: Context, url: String, size: Int): Bitmap? {
        cached(url, size)?.let { return it }
        if (url in bare) return null
        val bytes = runCatching { if (url.startsWith("http")) download(url) else embedded(context, url).also { if (it == null) bare += url } }
            .getOrNull() ?: return null
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= size) sample *= 2
        val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
        return bitmap?.also { cache.put("$size|$url", it) }
    }

    private fun download(url: String): ByteArray {
        val c = URL(url).openConnection() as HttpURLConnection
        c.connectTimeout = 8000
        c.readTimeout = 8000
        try {
            return c.inputStream.use { it.upTo(4 shl 20) }
        } finally {
            c.disconnect()
        }
    }

    private fun embedded(context: Context, uri: String): ByteArray? {
        val retriever = MediaMetadataRetriever()
        try {
            retriever.setDataSource(context, Uri.parse(uri))
            return retriever.embeddedPicture
        } finally {
            retriever.release()
        }
    }

    private fun InputStream.upTo(max: Int): ByteArray {
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(32 * 1024)
        while (out.size() <= max) {
            val n = read(buffer)
            if (n < 0) break
            out.write(buffer, 0, n)
        }
        return out.toByteArray()
    }

    private fun pixels(bitmap: Bitmap, size: Int): IntArray {
        // чужой плеер может отдать картинку, которую нельзя читать попиксельно
        val plain = if (bitmap.config == Bitmap.Config.HARDWARE) bitmap.copy(Bitmap.Config.ARGB_8888, false) else bitmap
        val px = IntArray(size * size)
        Bitmap.createScaledBitmap(plain, size, size, true).getPixels(px, 0, size, 0, 0, size, size)
        return px
    }

    /** Главный цвет обложки — та же формула, что на ПК (Ui.AccentOf) */
    fun accent(bitmap: Bitmap): Color {
        var r = 0.0
        var g = 0.0
        var b = 0.0
        var sum = 0.0
        for (p in pixels(bitmap, 16)) {
            val pr = (p shr 16 and 255) / 255.0
            val pg = (p shr 8 and 255) / 255.0
            val pb = (p and 255) / 255.0
            val max = maxOf(pr, pg, pb)
            val weight = 0.05 + (max - minOf(pr, pg, pb)) * max // насыщенные и светлые важнее серых
            r += pr * weight
            g += pg * weight
            b += pb * weight
            sum += weight
        }
        val hsv = FloatArray(3)
        android.graphics.Color.RGBToHSV((r / sum * 255).toInt(), (g / sum * 255).toInt(), (b / sum * 255).toInt(), hsv)
        if (hsv[1] < 0.12f) return Color(0xFFF0F0F5)
        return Color.hsv(hsv[0], (hsv[1] * 1.3f).coerceIn(0.5f, 0.85f), 0.98f)
    }

    /** Обложка, размытая до цветных пятен: маленькая картинка, которую дёшево растянуть на весь экран */
    fun soften(bitmap: Bitmap): Bitmap {
        val n = 48
        var px = pixels(bitmap, n)
        repeat(3) { px = blur(blur(px, n, 1, n), n, n, 1) }
        return Bitmap.createBitmap(px, n, n, Bitmap.Config.ARGB_8888)
    }

    private fun blur(src: IntArray, n: Int, step: Int, line: Int): IntArray {
        val radius = 5
        val out = IntArray(src.size)
        for (row in 0 until n) for (i in 0 until n) {
            var r = 0
            var g = 0
            var b = 0
            for (d in -radius..radius) {
                val p = src[row * line + (i + d).coerceIn(0, n - 1) * step]
                r += p shr 16 and 255
                g += p shr 8 and 255
                b += p and 255
            }
            val k = radius * 2 + 1
            out[row * line + i * step] = (255 shl 24) or (r / k shl 16) or (g / k shl 8) or (b / k)
        }
        return out
    }
}

@Composable
fun coverBitmap(url: String, size: Int = 600): Bitmap? {
    val context = LocalContext.current.applicationContext
    // уже загруженная нужна в том же кадре, иначе при свайпе мигнёт старая
    var bitmap by remember(url, size) { mutableStateOf(Covers.cached(url, size)) }
    LaunchedEffect(url, size) {
        if (bitmap == null && !Covers.settled(url, size)) bitmap = withContext(Dispatchers.IO) { Covers.load(context, url, size) }
    }
    return bitmap
}

/** Обложка для фона: пока новая грузится, остаётся прежняя */
@Composable
fun lastingCover(url: String, art: Bitmap?): Bitmap? {
    val loaded = coverBitmap(url)
    val last = remember { arrayOfNulls<Bitmap>(1) }
    val shown = art ?: loaded ?: if (Covers.settled(url, 600)) null else last[0]
    SideEffect { last[0] = shown }
    return shown
}
