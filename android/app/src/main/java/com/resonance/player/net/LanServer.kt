package com.resonance.player.net

import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.security.SecureRandom
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.Semaphore
import kotlin.concurrent.thread

/** Файл трека для отдачи по сети; open(from) открывает поток с указанного байта */
class Media(val length: Long, val mime: String, val open: (from: Long) -> InputStream)

/** Что устройство даёт по сети. Вызывается из потоков сервера. */
interface LanHost {
    fun state(): DeviceState
    fun library(offset: Int, limit: Int): List<RemoteTrack>
    fun command(command: Command, from: InetAddress): Boolean
    fun media(id: String): Media?
    fun art(id: String): ByteArray?
}

/**
 * Небольшой HTTP-сервер: /state, /library, /command, /stream/{id}, /art/{id}.
 * На телефоне кода нет: пускаем любое устройство домашней сети (частные адреса) и не пускаем
 * запросы из веб-страниц. X-Code и ?code= от старых версий просто не смотрим.
 * Билеты остались только для совместимости: их ждут в команде open старые версии.
 */
class LanServer(
    private val host: LanHost,
    private val requestedPort: Int = DEFAULT_PORT,
) {
    private var socket: ServerSocket? = null
    private val pool = Executors.newCachedThreadPool()
    private val slots = Semaphore(24)
    private val tickets = ConcurrentHashMap<String, String>() // билет -> id трека

    val port: Int get() = socket?.localPort ?: 0

    fun start() {
        val server = try {
            ServerSocket(requestedPort)
        } catch (e: IOException) {
            ServerSocket(0) // порт занят — берём свободный, он уйдёт в маяк
        }
        socket = server
        thread(name = "resonance-lan", isDaemon = true) {
            while (!server.isClosed) {
                val client = try { server.accept() } catch (e: IOException) { break }
                if (!client.inetAddress.isLocalNetwork() || !slots.tryAcquire()) {
                    client.close()
                    continue
                }
                pool.execute {
                    try {
                        client.use { serve(it) }
                    } catch (e: Exception) {
                        // оборванное соединение или кривой запрос — клиенту просто закрываем
                    } finally {
                        slots.release()
                    }
                }
            }
        }
    }

    fun stop() {
        runCatching { socket?.close() }
        socket = null
        tickets.clear()
        pool.shutdownNow()
    }

    fun ticketFor(trackId: String): String {
        val bytes = ByteArray(16).also { SecureRandom().nextBytes(it) }
        val ticket = bytes.joinToString("") { "%02x".format(it) }
        if (tickets.size > 50) tickets.clear()
        tickets[ticket] = trackId
        return ticket
    }

    private class Request(val method: String, val path: String, val query: Map<String, String>, val headers: Map<String, String>)

    private fun serve(client: Socket) {
        client.soTimeout = 10_000
        val input = client.getInputStream()
        val out = client.getOutputStream()
        val request = readHead(input) ?: return

        // запрос из веб-страницы (чужой сайт в браузере) не принимаем
        if ("origin" in request.headers) return reply(out, 403)

        val parts = request.path.trim('/').split('/', limit = 2)
        val id = parts.getOrElse(1) { "" }
        val fileRequest = request.method == "GET" && (parts[0] == "stream" || parts[0] == "art")

        when {
            request.method == "GET" && request.path == "/state" -> reply(out, 200, host.state().json())
            request.method == "GET" && request.path == "/library" -> {
                val offset = request.query["offset"]
                if (offset == null) reply(out, 200, tracksJson(host.library(0, Int.MAX_VALUE)))
                else {
                    val start = offset.toIntOrNull()?.takeIf { it in 0..100_000 } ?: return reply(out, 400)
                    val page = host.library(start, 501)
                    val next = if (page.size > 500) start + 500 else null
                    reply(out, 200, tracksJson(page.take(500), next))
                }
            }
            request.method == "POST" && request.path == "/command" -> {
                val length = request.headers["content-length"]?.toIntOrNull() ?: 0
                if (length !in 1..MAX_BODY) return reply(out, 400)
                val body = ByteArray(length)
                var read = 0
                while (read < length) {
                    val n = input.read(body, read, length - read)
                    if (n < 0) return
                    read += n
                }
                val command = runCatching { Command.parse(String(body, Charsets.UTF_8)) }.getOrNull() ?: return reply(out, 400)
                reply(out, if (host.command(command, client.inetAddress)) 200 else 409)
            }
            fileRequest && parts[0] == "stream" -> stream(out, host.media(id) ?: return reply(out, 404), request.headers["range"])
            fileRequest && parts[0] == "art" -> {
                val art = host.art(id) ?: return reply(out, 404)
                head(out, 200, "image/jpeg", art.size.toLong())
                out.write(art)
            }
            else -> reply(out, 404)
        }
    }

    private fun stream(out: OutputStream, media: Media, range: String?) {
        var from = 0L
        var to = media.length - 1
        val match = range?.let { Regex("bytes=(\\d{0,15})-(\\d{0,15})").matchEntire(it.trim()) }
        if (match != null) {
            val (a, b) = match.destructured
            if (a.isNotEmpty()) {
                from = a.toLong()
                if (b.isNotEmpty()) to = minOf(b.toLong(), to)
            } else if (b.isNotEmpty()) {
                from = maxOf(0, media.length - b.toLong())
            }
            if (from > to) return head(out, 416, "text/plain", 0, "Content-Range: bytes */${media.length}\r\n")
        }
        val count = to - from + 1
        val extra = if (match != null) "Content-Range: bytes $from-$to/${media.length}\r\n" else ""
        head(out, if (match != null) 206 else 200, media.mime, count, "Accept-Ranges: bytes\r\n$extra")
        media.open(from).use { source ->
            val buffer = ByteArray(64 * 1024)
            var left = count
            while (left > 0) {
                val n = source.read(buffer, 0, minOf(left, buffer.size.toLong()).toInt())
                if (n < 0) break
                out.write(buffer, 0, n)
                left -= n
            }
        }
    }

    private fun readHead(input: InputStream): Request? {
        val bytes = ByteArrayOutputStream()
        var tail = 0
        while (tail != 0x0D0A0D0A) {
            val b = input.read()
            if (b < 0 || bytes.size() >= MAX_HEAD) return null
            bytes.write(b)
            tail = (tail shl 8) or b
        }
        val lines = bytes.toString("UTF-8").split("\r\n")
        val first = lines[0].split(' ')
        if (first.size != 3) return null
        val target = first[1]
        val query = target.substringAfter('?', "").split('&').filter { '=' in it }
            .associate { it.substringBefore('=') to URLDecoder.decode(it.substringAfter('='), "UTF-8") }
        val headers = lines.drop(1).filter { ':' in it }
            .associate { it.substringBefore(':').trim().lowercase() to it.substringAfter(':').trim() }
        return Request(first[0], target.substringBefore('?'), query, headers)
    }

    private fun head(out: OutputStream, status: Int, type: String, length: Long, extra: String = "") {
        out.write(
            "HTTP/1.1 $status R\r\nContent-Type: $type\r\nContent-Length: $length\r\n${extra}Connection: close\r\n\r\n"
                .toByteArray(Charsets.US_ASCII)
        )
    }

    private fun reply(out: OutputStream, status: Int, json: String = "{}") {
        val body = json.toByteArray(Charsets.UTF_8)
        head(out, status, "application/json; charset=utf-8", body.size.toLong())
        out.write(body)
        out.flush()
    }

    private companion object {
        const val MAX_HEAD = 8192
        const val MAX_BODY = 65536
    }
}
