package com.resonance.player.net

import org.json.JSONArray
import org.json.JSONObject
import java.net.InetAddress

/*
 * Протокол Resonance в локальной сети — общий с плеером на ПК (src/player/Lan.cs).
 * Поиск: каждое видимое устройство раз в 2 с шлёт UDP-маяк на порт BEACON_PORT.
 * Управление: HTTP на порту из маяка, без кода — только из домашней сети.
 * Старые версии спрашивают код ответом 401 — тогда он уходит в заголовке X-Code.
 */
const val BEACON_PORT = 47800
const val DEFAULT_PORT = 47801

data class Beacon(val id: String, val name: String, val kind: String, val port: Int) {
    fun json(): String = JSONObject()
        .put("app", "resonance").put("v", 1)
        .put("id", id).put("name", name).put("kind", kind).put("port", port)
        .toString()

    companion object {
        fun parse(text: String): Beacon? = runCatching {
            val o = JSONObject(text)
            if (o.getString("app") != "resonance") return null
            val port = o.getInt("port")
            if (port !in 1..65535) return null
            Beacon(o.getString("id").take(64), o.getString("name").take(64), o.optString("kind").take(8), port)
        }.getOrNull()
    }
}

/** Что играет на устройстве. Время — в секундах, position — на момент ответа. */
data class DeviceState(
    val name: String = "",
    val kind: String = "",
    val hasTrack: Boolean = false,
    val playing: Boolean = false,
    val trackId: String = "",
    val title: String = "",
    val artist: String = "",
    val duration: Double = 0.0,
    val position: Double = 0.0,
    val volume: Double = 0.0,
    /** Файл трека можно получить по сети — значит, можно слушать вместе и забрать к себе */
    val stream: Boolean = false,
    /** Устройство само повторяет за другим */
    val following: Boolean = false,
    /** Обложка трека из интернета (http/https), если есть; иначе — /art/{trackId}, когда stream */
    val cover: String = "",
    val queue: List<RemoteTrack>? = null,
) {
    fun json(): String = JSONObject()
        .put("name", name).put("kind", kind).put("hasTrack", hasTrack).put("playing", playing)
        .put("trackId", trackId).put("title", title).put("artist", artist)
        .put("duration", duration).put("position", position).put("volume", volume)
        .put("stream", stream).put("following", following).put("cover", cover)
        .apply { queue?.let { put("queue", trackArray(it)) } }
        .toString()

    companion object {
        fun parse(text: String): DeviceState {
            val o = JSONObject(text)
            return DeviceState(
                o.optString("name"), o.optString("kind"), o.optBoolean("hasTrack"), o.optBoolean("playing"),
                o.optString("trackId"), o.optString("title"), o.optString("artist"),
                o.optDouble("duration", 0.0), o.optDouble("position", 0.0), o.optDouble("volume", 0.0),
                o.optBoolean("stream"), o.optBoolean("following"),
                o.optString("cover").takeIf { it.length <= 500 && Regex("https?://[^\\s]+").matches(it) }.orEmpty(),
                o.optJSONArray("queue")?.let { parseTracks(JSONObject().put("tracks", it)).take(50) },
            )
        }
    }
}

data class RemoteTrack(val id: String, val title: String, val artist: String, val duration: Double)

private fun trackArray(tracks: List<RemoteTrack>): JSONArray {
    val a = JSONArray()
    tracks.forEach {
        a.put(JSONObject().put("id", it.id).put("title", it.title).put("artist", it.artist).put("duration", it.duration))
    }
    return a
}

fun tracksJson(tracks: List<RemoteTrack>, next: Int? = null): String {
    return JSONObject().put("tracks", trackArray(tracks)).apply { if (next != null) put("next", next) }.toString()
}

fun parseTracks(text: String): List<RemoteTrack> = parseTracks(JSONObject(text))

internal fun parseTracks(page: JSONObject): List<RemoteTrack> {
    val a = page.getJSONArray("tracks")
    return List(a.length()) {
        val o = a.getJSONObject(it)
        RemoteTrack(o.getString("id"), o.optString("title"), o.optString("artist"), o.optDouble("duration", 0.0))
    }
}

/**
 * Команда устройству: play, pause, next, prev, seek (value — секунды), volume (0..1),
 * playId (id из библиотеки устройства), open (играть трек отправителя: port, id, ticket, position).
 * Яндекс Музыка на самом устройстве (нужен вход): link (id — путь ссылки music.yandex.ru, например
 * "track/123" или "album/1/track/123"; value — с какой секунды), wave (id — волна, "user:onyourwave"),
 * list (id — номер своего плейлиста, "3" — «Мне нравится»).
 */
data class Command(
    val cmd: String,
    val value: Double = 0.0,
    val id: String = "",
    val port: Int = 0,
    val ticket: String = "",
    val title: String = "",
    val artist: String = "",
    val items: List<Command> = emptyList(),
) {
    fun json(): String = JSONObject()
        .apply { if (items.isNotEmpty()) put("items", JSONArray().also { a -> items.forEach { a.put(JSONObject(it.json())) } }) }
        .put("cmd", cmd).put("value", value).put("id", id).put("port", port)
        .put("ticket", ticket).put("title", title).put("artist", artist)
        .toString()

    companion object {
        fun parse(text: String): Command = parseOne(JSONObject(text), true)
        private fun parseOne(o: JSONObject, root: Boolean): Command {
            val items = o.optJSONArray("items")
            require(items == null || (root && items.length() in 1..50))
            val value = o.optDouble("value", 0.0)
            return Command(
                o.getString("cmd"), if (value.isFinite()) value else 0.0, o.optString("id").take(64),
                o.optInt("port"), o.optString("ticket").take(64),
                o.optString("title").take(200), o.optString("artist").take(200),
                if (items == null) emptyList() else List(items.length()) { parseOne(items.getJSONObject(it), false) },
            )
        }
    }
}

/** Отвечаем только устройствам из домашней сети */
fun InetAddress.isLocalNetwork(): Boolean =
    isLoopbackAddress || isSiteLocalAddress || isLinkLocalAddress ||
        // IPv6 fc00::/7
        (address.size == 16 && (address[0].toInt() and 0xFE) == 0xFC)
