package com.resonance.player.ym

import android.annotation.SuppressLint
import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.SystemClock
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.io.IOException
import java.net.Inet4Address
import java.net.URLEncoder
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.Collections
import java.util.UUID
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager
import kotlin.coroutines.resume
import kotlin.math.abs

enum class Phase { OFF, SEARCH, CONNECTING, CONNECTED }

data class StationState(
    val phase: Phase = Phase.OFF,
    val name: String = "",
    val note: String = "",
    val hasTrack: Boolean = false,
    val playing: Boolean = false,
    val trackId: String = "",
    val title: String = "",
    val artist: String = "",
    val cover: String = "",
    val duration: Double = 0.0,
    val progress: Double = 0.0,
    val volume: Double = 0.0,
    val at: Long = 0,
    val seq: Int = 0,
) {
    val connected get() = phase == Phase.CONNECTED

    fun position(now: Long): Double =
        (progress + if (playing) (now - at) / 1000.0 else 0.0).coerceIn(0.0, if (duration > 0) duration else Double.MAX_VALUE)

    /** Как назвать колонку в интерфейсе */
    val label: String
        get() = when {
            name.isEmpty() -> "Яндекс Станция"
            name.contains("станци", ignoreCase = true) -> name
            else -> "Станция «$name»"
        }

    /** Новое состояние из сообщения колонки; null — сообщение не о состоянии */
    fun updated(message: String, now: Long): StationState? {
        val state = runCatching { JSONObject(message).optJSONObject("state") }.getOrNull() ?: return null
        val player = state.optJSONObject("playerState")
        val title = player?.optString("title").orEmpty()
        return copy(
            hasTrack = title.isNotEmpty(),
            playing = state.optBoolean("playing"),
            volume = state.optDouble("volume", volume),
            trackId = player?.optString("id").orEmpty(),
            title = title,
            artist = player?.optString("subtitle").orEmpty(),
            cover = player?.optJSONObject("extra")?.optString("coverURI").orEmpty(),
            duration = player?.optDouble("duration", 0.0) ?: 0.0,
            progress = player?.optDouble("progress", 0.0) ?: 0.0,
            at = now,
            seq = seq + 1,
        )
    }
}

/** Что включить на колонке: type — track, album, playlist, radio */
data class StationMusic(val type: String, val id: String)

/**
 * Яндекс Станция в домашней сети — протокол «Глагол», как в программе для ПК (src/Station.cs).
 * Подключение живёт, пока открыт экран.
 */
class Station(context: Context, private val yandex: Yandex, private val scope: CoroutineScope) {
    private val nsd = context.getSystemService(NsdManager::class.java)
    val state = MutableStateFlow(StationState())
    private var job: Job? = null
    @Volatile private var socket: WebSocket? = null
    @Volatile private var token = ""

    fun start() {
        if (job?.isActive == true || !yandex.signedIn) return
        job = scope.launch(Dispatchers.IO) {
            var fails = 0
            while (isActive) {
                try {
                    connect()
                    fails = 0
                } catch (e: CancellationException) {
                    throw e
                } catch (e: NotSignedIn) {
                    return@launch
                } catch (e: Exception) {
                    state.value = StationState(Phase.SEARCH, note = e.message ?: "Нет связи")
                }
                fails++
                delay(minOf(30_000L, 2000L * fails))
            }
        }
    }

    fun stop() {
        job?.cancel()
        job = null
        socket?.cancel()
        socket = null
        state.value = StationState()
    }

    private suspend fun connect() {
        state.update { StationState(Phase.SEARCH, note = it.note) }
        val devices = yandex.api("$QUASAR/device_list").optJSONArray("devices")
        if (devices == null || devices.length() == 0) throw IOException("К аккаунту не привязана ни одна колонка")
        val found = browse()
        val (device, address) = (0 until devices.length()).map { devices.getJSONObject(it) }
            .firstNotNullOfOrNull { d -> found[d.optString("id")]?.let { d to it } }
            ?: throw IOException("Колонка не найдена. Телефон и Станция должны быть в одной сети")
        val query = "device_id=${enc(device.getString("id"))}&platform=${enc(device.optString("platform"))}"
        token = yandex.api("$QUASAR/token?$query").optString("token").ifEmpty { throw IOException("Колонка не выдала токен") }
        val name = device.optString("name")
        state.value = StationState(Phase.CONNECTING, name)

        val messages = Channel<String>(Channel.UNLIMITED)
        val (host, port) = address
        val ws = client(host).newWebSocket(
            Request.Builder().url("https://${if (':' in host) "[$host]" else host}:$port/").build(),
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    messages.trySend("")
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    messages.trySend(text)
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    messages.close()
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    messages.close(IOException("Связь с колонкой прервалась"))
                }
            },
        )
        try {
            withTimeoutOrNull(8000) { messages.receive() } ?: throw IOException("Колонка не отвечает")
            socket = ws
            state.value = StationState(Phase.CONNECTED, name)
            send(JSONObject().put("command", "softwareVersion"))
            while (true) {
                // колонка шлёт состояние раз в несколько секунд: долгое молчание — обрыв
                val message = withTimeoutOrNull(20_000) { messages.receiveCatching() } ?: break
                message.exceptionOrNull()?.let { throw it }
                val text = message.getOrNull() ?: break
                state.update { it.updated(text, SystemClock.elapsedRealtime()) ?: it }
            }
        } finally {
            if (socket === ws) socket = null
            ws.cancel()
        }
    }

    // ---------- команды ----------

    private fun send(payload: JSONObject): Boolean = socket?.send(
        JSONObject().put("conversationToken", token).put("id", UUID.randomUUID().toString())
            .put("payload", payload).put("sentTime", System.currentTimeMillis()).toString()
    ) ?: false

    /** play, stop, next, prev */
    fun command(name: String) = send(JSONObject().put("command", name))
    fun seek(seconds: Double) = send(JSONObject().put("command", "rewind").put("position", seconds.coerceAtLeast(0.0)))
    fun setVolume(value: Double) =
        send(JSONObject().put("command", "setVolume").put("volume", Math.round(value.coerceIn(0.0, 1.0) * 100) / 100.0))

    fun play(music: StationMusic) = send(JSONObject().put("command", "playMusic").put("type", music.type).put("id", music.id))

    /**
     * Перенести трек на колонку с того же места. started — когда она подтвердила, что играет его.
     * null — всё получилось, иначе что пошло не так.
     */
    suspend fun transfer(id: String, position: Double, started: () -> Unit): String? {
        val before = state.value.seq
        if (!state.value.connected || !play(StationMusic("track", id))) return "Колонка не подключена"
        withTimeoutOrNull(8000) { state.first { it.seq > before && it.playing && it.trackId == id } }
            ?: return "Станция не подтвердила запуск трека"
        started()
        if (position <= 0.5) return null
        val seeked = state.value.seq
        seek(position)
        val ok = withTimeoutOrNull(3500) {
            state.first { it.seq > seeked && it.trackId == id && abs(it.progress - position) <= 3 }
        }
        return if (ok != null) null else "Трек играет на Станции. Позицию перенести не удалось"
    }

    /** Ссылка на Яндекс Музыку → что включить на колонке. Блокирующий: владельца плейлиста узнаём у Музыки. */
    fun fromLink(text: String): StationMusic? {
        parseLink(text)?.let { return it }
        val own = Regex("music\\.yandex\\.[a-z]+/users/([^/?#\\s]+)/playlists/([0-9]+)").find(text)
        val shared = Regex("music\\.yandex\\.[a-z]+/playlists/([A-Za-z0-9.-]+)").find(text)
        val path = when {
            own != null -> "/users/${own.groupValues[1]}/playlists/${own.groupValues[2]}"
            shared != null -> "/playlist/${shared.groupValues[1]}"
            else -> return null
        }
        val result = yandex.api(path).optJSONObject("result") ?: return null
        val owner = result.optJSONObject("owner")?.optString("uid").orEmpty()
        val kind = result.optString("kind")
        return if (owner.isEmpty() || kind.isEmpty()) null else StationMusic("playlist", "$owner:$kind")
    }

    // ---------- поиск в сети ----------

    /** Номер колонки → адрес и порт */
    @Suppress("DEPRECATION")
    private suspend fun browse(): Map<String, Pair<String, Int>> {
        val services = Collections.synchronizedList(mutableListOf<NsdServiceInfo>())
        val listener = object : NsdManager.DiscoveryListener {
            override fun onServiceFound(info: NsdServiceInfo) {
                services += info
            }

            override fun onServiceLost(info: NsdServiceInfo) {}
            override fun onDiscoveryStarted(type: String) {}
            override fun onDiscoveryStopped(type: String) {}
            override fun onStartDiscoveryFailed(type: String, error: Int) {}
            override fun onStopDiscoveryFailed(type: String, error: Int) {}
        }
        nsd.discoverServices("_yandexio._tcp", NsdManager.PROTOCOL_DNS_SD, listener)
        try {
            delay(3000)
        } finally {
            runCatching { nsd.stopServiceDiscovery(listener) }
        }
        val result = mutableMapOf<String, Pair<String, Int>>()
        for (service in services.toList().distinctBy { it.serviceName }) {
            val info = withTimeoutOrNull(3000) { resolve(service) } ?: continue
            val id = info.attributes["deviceId"]?.let { String(it) } ?: continue
            val address = if (Build.VERSION.SDK_INT >= 34) {
                info.hostAddresses.firstOrNull { it is Inet4Address } ?: info.hostAddresses.firstOrNull()
            } else {
                info.host
            }
            val host = address?.hostAddress?.substringBefore('%') ?: continue
            result[id] = host to info.port
        }
        return result
    }

    @Suppress("DEPRECATION")
    private suspend fun resolve(service: NsdServiceInfo): NsdServiceInfo? = suspendCancellableCoroutine { next ->
        nsd.resolveService(service, object : NsdManager.ResolveListener {
            override fun onServiceResolved(info: NsdServiceInfo) {
                if (next.isActive) next.resume(info)
            }

            override fun onResolveFailed(info: NsdServiceInfo, error: Int) {
                if (next.isActive) next.resume(null)
            }
        })
    }

    /* у колонки самоподписанный сертификат: этот клиент ходит только к её адресу в домашней сети */
    @SuppressLint("CustomX509TrustManager", "TrustAllX509TrustManager")
    private fun client(host: String): OkHttpClient {
        val trust = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<X509Certificate>, type: String) {}
            override fun checkServerTrusted(chain: Array<X509Certificate>, type: String) {}
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val ssl = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), SecureRandom()) }
        return base.newBuilder().sslSocketFactory(ssl.socketFactory, trust)
            .hostnameVerifier { name, _ -> name.trim('[', ']') == host }
            .followRedirects(false)
            .build()
    }

    companion object {
        private const val QUASAR = "https://quasar.yandex.net/glagol"
        private val base by lazy {
            OkHttpClient.Builder().connectTimeout(8, TimeUnit.SECONDS).pingInterval(25, TimeUnit.SECONDS).build()
        }

        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")

        /** Трек или альбом по ссылке — без запросов */
        fun parseLink(text: String): StationMusic? {
            if (!Regex("https?://music\\.yandex\\.[a-z]+/").containsMatchIn(text)) return null
            Regex("/track/([0-9]{1,12})").find(text)?.let { return StationMusic("track", it.groupValues[1]) }
            Regex("/album/([0-9]{1,12})").find(text)?.let { return StationMusic("album", it.groupValues[1]) }
            return null
        }
    }
}
