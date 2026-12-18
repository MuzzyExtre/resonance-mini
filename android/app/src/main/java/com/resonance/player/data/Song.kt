package com.resonance.player.data

import org.json.JSONArray
import org.json.JSONObject

/**
 * Один трек: файл на телефоне или трек Яндекс Музыки.
 * key — номер в медиатеке Android или «ym-номер»; он же номер трека в сети.
 */
data class Song(
    val key: String,
    val title: String,
    val artist: String,
    val album: String = "",
    val duration: Double = 0.0,
    val uri: String,
    /** Обложка: content:// у своего файла, https-шаблон Яндекса с %% вместо размера */
    val cover: String = "",
    val ymId: String = "",
    val albumId: String = "",
    val mime: String = "audio/mpeg",
    /** Папка своего файла */
    val folder: String = "",
) {
    val isYandex get() = ymId.isNotEmpty()

    fun coverUrl(size: Int): String = if (isYandex) yandexImage(cover, size) else cover

    fun toJson(): JSONObject = JSONObject()
        .put("k", key).put("t", title).put("a", artist).put("b", album).put("d", duration).put("u", uri)
        .put("c", cover).put("y", ymId).put("al", albumId).put("m", mime)

    companion object {
        fun fromJson(o: JSONObject) = Song(
            o.getString("k"), o.optString("t"), o.optString("a"), o.optString("b"), o.optDouble("d", 0.0),
            o.getString("u"), o.optString("c"), o.optString("y"), o.optString("al"), o.optString("m", "audio/mpeg"),
        )

        fun yandex(id: String, title: String, artist: String, album: String, duration: Double, cover: String, albumId: String) =
            Song("ym-$id", title, artist, album, duration, "ym://$id", cover, id, albumId)
    }
}

/** Адрес картинки Яндекса: в шаблоне %% — место для размера */
fun yandexImage(uri: String, size: Int): String =
    if (uri.isEmpty()) "" else (if (uri.startsWith("https://")) uri else "https://$uri").replace("%%", "${size}x$size")

fun List<Song>.toJson(): JSONArray = JSONArray().also { a -> forEach { a.put(it.toJson()) } }

fun songsFromJson(a: JSONArray?): List<Song> =
    if (a == null) emptyList() else (0 until a.length()).mapNotNull { runCatching { Song.fromJson(a.getJSONObject(it)) }.getOrNull() }
