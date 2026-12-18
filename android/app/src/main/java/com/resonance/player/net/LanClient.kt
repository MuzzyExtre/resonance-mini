package com.resonance.player.net

import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

/** Устройство старой версии спрашивает код (ответ 401) */
class WrongCode : IOException("Это устройство старой версии и просит свой код")

/**
 * Запросы к другому устройству. Блокирующие — вызывать не из главного потока.
 * Код нужен только старым версиям; пустой — не шлём.
 */
class LanClient(private val host: String, private val port: Int, private val code: String = "") {
    private val base get() = "http://${if (':' in host) "[$host]" else host}:$port"

    fun state(): DeviceState = DeviceState.parse(request("/state"))

    fun library(): List<RemoteTrack> = readLibrary { request("/library?offset=$it") }

    internal fun readLibrary(load: (Int) -> String): List<RemoteTrack> {
        val tracks = ArrayList<RemoteTrack>()
        while (true) {
            // Старые серверы игнорируют offset и отдают один ответ без next.
            val page = org.json.JSONObject(load(tracks.size))
            val batch = parseTracks(page)
            tracks.addAll(batch)
            if (!page.has("next")) return tracks
            if (batch.isEmpty() || page.optInt("next", -1) != tracks.size || tracks.size >= 100_000)
                throw IOException("Некорректная страница библиотеки")
        }
    }

    /** false — устройство не смогло выполнить команду */
    fun send(command: Command): Boolean = try {
        request("/command", command.json())
        true
    } catch (e: Refused) {
        false
    }

    private val withCode get() = if (code.isEmpty()) "" else "?code=$code"

    fun streamUrl(id: String): String = "$base/stream/$id$withCode"

    fun artUrl(id: String): String = "$base/art/$id$withCode"

    private class Refused : IOException("Устройство отклонило команду")

    private fun request(path: String, body: String? = null): String {
        val connection = URL(base + path).openConnection() as HttpURLConnection
        try {
            connection.connectTimeout = 2500
            connection.readTimeout = 5000
            if (code.isNotEmpty()) connection.setRequestProperty("X-Code", code)
            if (body != null) {
                val bytes = body.toByteArray(Charsets.UTF_8)
                connection.requestMethod = "POST"
                connection.doOutput = true
                connection.setFixedLengthStreamingMode(bytes.size)
                connection.outputStream.use { it.write(bytes) }
            }
            return when (val status = connection.responseCode) {
                200 -> connection.inputStream.use { readLimited(it) }
                401 -> throw WrongCode()
                409 -> throw Refused()
                429 -> throw IOException("Слишком много неверных кодов — подождите 5 минут")
                else -> throw IOException("Ответ устройства: $status")
            }
        } finally {
            connection.disconnect()
        }
    }

    private fun readLimited(input: java.io.InputStream): String {
        val out = java.io.ByteArrayOutputStream()
        val buffer = ByteArray(16 * 1024)
        while (true) {
            val n = input.read(buffer)
            if (n < 0) break
            out.write(buffer, 0, n)
            if (out.size() > 8 shl 20) throw IOException("Слишком большой ответ")
        }
        return out.toString("UTF-8")
    }
}
