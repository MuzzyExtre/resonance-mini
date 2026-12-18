package com.resonance.player.lyrics

import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import kotlin.math.abs

data class LyricLine(val at: Double, val text: String)

/** lines — по времени; пусто — текст без привязки (plain) */
data class Lyrics(val lines: List<LyricLine> = emptyList(), val plain: String = "", val instrumental: Boolean = false) {
    val found get() = lines.isNotEmpty() || plain.isNotEmpty() || instrumental

    /** Строка, что звучит в момент at; -1 — ещё до первой */
    fun lineAt(seconds: Double): Int = lines.indexOfLast { it.at <= seconds }
}

/** [мм:сс.хх] строка — можно несколько отметок на строке; [offset:±мс] сдвигает всё */
fun parseLrc(text: String): Lyrics {
    var offset = 0.0
    val lines = mutableListOf<LyricLine>()
    val plain = StringBuilder()
    val stamp = Regex("\\[(\\d{1,3}):(\\d{1,2}(?:[.:]\\d{1,3})?)]")
    for (raw in text.replace("\r", "").split('\n')) {
        val line = raw.trim()
        val shift = Regex("\\[offset:\\s*([+-]?\\d{1,7})\\s*]", RegexOption.IGNORE_CASE).matchEntire(line)
        if (shift != null) {
            offset = shift.groupValues[1].toInt() / 1000.0
            continue
        }
        val stamps = stamp.findAll(line).toList()
        val words = line.replace(Regex("\\[[^]]*]"), "").trim()
        if (stamps.isEmpty()) {
            if (!Regex("\\[[a-z]+:.*]", RegexOption.IGNORE_CASE).matches(line)) plain.appendLine(line)
            continue
        }
        for (m in stamps) {
            val at = m.groupValues[1].toInt() * 60 + m.groupValues[2].replace(':', '.').toDouble()
            lines += LyricLine((at - offset).coerceAtLeast(0.0), words)
        }
    }
    lines.sortBy { it.at }
    return Lyrics(lines, if (lines.isEmpty()) plain.toString().trim() else "")
}

/** Открытая база LRCLIB: уходят только название, исполнитель и длительность */
object LyricsBook {
    private val known = LinkedHashMap<String, Lyrics>()

    /** null — база не ответила (можно спросить снова); пустой — текста у песни нет */
    fun find(artist: String, title: String, duration: Double): Lyrics? {
        val key = "$artist|$title|${duration.toInt()}".lowercase()
        synchronized(known) { known[key] }?.let { return it }
        val result = search(artist, title, duration) ?: return null
        synchronized(known) {
            if (known.size > 100) known.clear()
            known[key] = result
        }
        return result
    }

    private fun search(artist: String, title: String, duration: Double): Lyrics? {
        // «Песня (Official Video) [Remastered]» → «Песня»; «Исполнитель, Другой feat. Третий» → «Исполнитель»
        val t = title.replace(Regex("\\s*[(\\[][^)\\]]*[)\\]]"), "").trim().ifEmpty { title.trim() }
        val a = artist.split(Regex(",|&| feat\\.? | ft\\.? ", RegexOption.IGNORE_CASE))[0].trim()
        if (t.isEmpty()) return Lyrics()
        val query = "search?track_name=${enc(t)}" + if (a.isEmpty()) "" else "&artist_name=${enc(a)}"
        var best = best(ask(query) ?: return null, duration)
        if (best == null && a.isNotEmpty()) best = best(ask("search?q=${enc("$a $t")}") ?: return null, duration)
        if (best == null) return Lyrics()
        if (best.optBoolean("instrumental")) return Lyrics(instrumental = true)
        val synced = text(best, "syncedLyrics")
        if (synced.isNotEmpty()) parseLrc(synced).let { if (it.lines.isNotEmpty()) return it }
        return Lyrics(plain = text(best, "plainLyrics").trim())
    }

    private fun text(o: JSONObject, key: String) = if (o.isNull(key)) "" else o.optString(key)

    /* ближе всего по длительности (не дальше четырёх секунд), с привязкой ко времени — лучше */
    private fun best(hits: JSONArray, duration: Double): JSONObject? =
        (0 until hits.length()).mapNotNull { hits.optJSONObject(it) }
            .map {
                val d = it.optDouble("duration", 0.0)
                it to (if (duration > 0 && d > 0) abs(d - duration) else 0.0)
            }
            .filter { it.second <= 4 }
            .minByOrNull { (hit, off) -> off + if (text(hit, "syncedLyrics").isNotEmpty()) 0 else 10 }
            ?.first

    private fun ask(path: String): JSONArray? = runCatching {
        val c = URL("https://lrclib.net/api/$path").openConnection() as HttpURLConnection
        try {
            c.connectTimeout = 10_000
            c.readTimeout = 10_000
            c.setRequestProperty("User-Agent", "Resonance/1.0")
            if (c.responseCode == 404) JSONArray() else JSONArray(c.inputStream.bufferedReader().use { it.readText() })
        } finally {
            c.disconnect()
        }
    }.getOrNull()

    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
}
