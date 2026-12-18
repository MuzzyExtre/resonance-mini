package com.resonance.player

import android.app.Application
import android.content.Context
import android.content.Intent
import android.media.AudioManager
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Build
import android.os.ParcelFileDescriptor
import androidx.media3.common.C
import androidx.media3.exoplayer.ExoPlayer
import com.resonance.player.data.Song
import com.resonance.player.data.Store
import com.resonance.player.data.readLibrary
import com.resonance.player.net.Beacon
import com.resonance.player.net.Command
import com.resonance.player.net.DeviceState
import com.resonance.player.net.Discovery
import com.resonance.player.net.LanClient
import com.resonance.player.net.LanHost
import com.resonance.player.net.LanServer
import com.resonance.player.net.Media
import com.resonance.player.net.Peer
import com.resonance.player.net.RemoteTrack
import com.resonance.player.player.Follower
import com.resonance.player.player.LinkService
import com.resonance.player.player.Playback
import com.resonance.player.player.PlaybackService
import com.resonance.player.player.REMOTE_PREFIX
import com.resonance.player.player.mediaItem
import com.resonance.player.player.PlayerWidget
import com.resonance.player.player.Players
import com.resonance.player.ym.Station
import com.resonance.player.ym.Yandex
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import java.io.FileInputStream
import java.net.InetAddress
import java.util.UUID

/** Всё общее на процесс: плеер, сеть и настройки. Плеер трогаем только из главного потока. */
class ResonanceApp : Application(), LanHost {
    val scope = MainScope()

    private val prefs by lazy { getSharedPreferences("resonance", Context.MODE_PRIVATE) }
    private val audio by lazy { getSystemService(AudioManager::class.java) }

    private val deviceId: String by lazy {
        prefs.getString("id", null) ?: UUID.randomUUID().toString().also { prefs.edit().putString("id", it).apply() }
    }
    val deviceName: String by lazy { Build.MODEL ?: "Android" }

    val messages = MutableStateFlow<String?>(null)
    val store: Store by lazy { Store(this) }
    val yandex: Yandex by lazy { Yandex(this) }
    val station: Station by lazy { Station(this, yandex, scope) }
    val players: Players by lazy { Players(this) }

    val playback: Playback by lazy {
        Playback(
            this, scope, store, yandex, { messages.value = it }, ::ensurePlaybackService, { PlayerWidget.update(this) },
        ).also {
            it.restore()
            it.loadRated()
        }
    }
    val player: ExoPlayer get() = playback.player

    val follower: Follower by lazy {
        Follower(scope, player, ::ensurePlaybackService).also {
            it.offsetMs = prefs.getInt("offset", 0)
            it.onFinished = { message -> if (message != null) messages.value = message }
        }
    }

    val discovery: Discovery by lazy { Discovery(deviceId) }
    private var server: LanServer? = null
    private var multicast: WifiManager.MulticastLock? = null
    private var screenVisible = false

    private val library = MutableStateFlow<List<Song>>(emptyList())
    val songs: StateFlow<List<Song>> = library
    val linkOn = MutableStateFlow(false)

    fun rescan() {
        scope.launch {
            library.value = withContext(Dispatchers.IO) {
                runCatching { readLibrary(this@ResonanceApp) }.getOrDefault(emptyList())
            }
        }
    }

    fun peerCode(peerId: String): String? = prefs.getString("peer:$peerId", null)
    fun savePeerCode(peerId: String, code: String?) = prefs.edit().putString("peer:$peerId", code).apply()
    fun client(peer: Peer): LanClient = LanClient(peer.host, peer.port, peerCode(peer.id).orEmpty())

    fun setOffset(ms: Int) {
        follower.offsetMs = ms
        prefs.edit().putInt("offset", ms).apply()
    }

    // ---------- воспроизведение ----------

    fun ensurePlaybackService() {
        val intent = Intent(this, PlaybackService::class.java)
        try {
            startService(intent)
        } catch (e: IllegalStateException) {
            // из фона (кнопка виджета) обычную службу запустить нельзя; сессия сама покажет уведомление, когда заиграет
            runCatching { startForegroundService(intent) }
        }
    }

    fun play(songs: List<Song>, index: Int) {
        follower.stop()
        playback.play(songs, index)
    }

    fun toggle() {
        follower.stop()
        if (player.isPlaying) player.pause() else resume()
    }

    private fun resume() {
        if (player.mediaItemCount == 0) return play(library.value, 0)
        player.prepare()
        player.play()
        ensurePlaybackService()
    }

    fun next() {
        follower.stop()
        player.seekToNext()
    }

    fun previous() {
        follower.stop()
        player.seekToPrevious()
    }

    fun seek(seconds: Double) {
        follower.stop()
        player.seekTo((seconds * 1000).toLong().coerceAtLeast(0))
    }

    /** Играть здесь трек другого устройства с того места, где он там сейчас */
    fun playStream(client: LanClient, state: DeviceState) {
        player.setMediaItem(
            mediaItem(
                REMOTE_PREFIX + state.trackId, client.streamUrl(state.trackId), state.title, state.artist,
                client.artUrl(state.trackId),
            ),
            (state.position * 1000).toLong(),
        )
        player.prepare()
        player.play()
        ensurePlaybackService()
    }

    var volume: Double
        get() = audio.getStreamVolume(AudioManager.STREAM_MUSIC).toDouble() / audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
        set(value) {
            val max = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
            audio.setStreamVolume(AudioManager.STREAM_MUSIC, Math.round(value.coerceIn(0.0, 1.0) * max).toInt(), 0)
        }

    /** Свои файлы и скачанное — то, что можно отдать по сети */
    private fun shared(): List<Song> = library.value + store.downloads.value

    private fun shared(key: String): Song? = shared().find { it.key == key }

    /** Что играет здесь — для интерфейса и для других устройств */
    private fun future(): List<Pair<Int, RemoteTrack>> {
        val result = mutableListOf<Pair<Int, RemoteTrack>>()
        var i = player.currentMediaItemIndex
        val timeline = player.currentTimeline
        if (i !in 0 until timeline.windowCount) return result
        while (result.size < 50) {
            i = timeline.getNextWindowIndex(i, androidx.media3.common.Player.REPEAT_MODE_OFF, player.shuffleModeEnabled)
            if (i == C.INDEX_UNSET) break
            val item = player.getMediaItemAt(i)
            val meta = item.mediaMetadata
            val key = "$i-" + System.identityHashCode(item).toUInt().toString(16)
            result += i to RemoteTrack(key, meta.title?.toString().orEmpty(), meta.artist?.toString().orEmpty(),
                playback.song(item.mediaId)?.duration ?: 0.0)
        }
        return result
    }

    fun snapshot(withQueue: Boolean = false): DeviceState {
        val item = player.currentMediaItem
        val id = item?.mediaId.orEmpty()
        val duration = player.duration.takeIf { it != C.TIME_UNSET }?.div(1000.0)
        val song = playback.song(id)
        return DeviceState(
            queue = if (withQueue) future().map { it.second } else null,
            name = deviceName, kind = "phone", hasTrack = item != null, playing = player.isPlaying,
            trackId = id,
            title = item?.mediaMetadata?.title?.toString().orEmpty(),
            artist = item?.mediaMetadata?.artist?.toString().orEmpty(),
            duration = duration ?: song?.duration ?: 0.0, position = player.currentPosition / 1000.0, volume = volume,
            stream = song != null && !id.startsWith(REMOTE_PREFIX) && (!song.isYandex || store.download(song.ymId) != null),
            following = follower.following.value != null,
            cover = song?.takeIf { it.isYandex }?.coverUrl(400).orEmpty(),
        )
    }

    // ---------- сеть ----------

    fun setScreenVisible(visible: Boolean) {
        screenVisible = visible
        updateDiscovery()
        if (visible) station.start() else station.stop()
    }

    private fun updateDiscovery() {
        if (screenVisible || linkOn.value) {
            if (multicast == null) {
                multicast = applicationContext.getSystemService(WifiManager::class.java)
                    .createMulticastLock("resonance").apply { setReferenceCounted(false); acquire() }
            }
            discovery.start()
        } else {
            discovery.stop()
            multicast?.release()
            multicast = null
        }
    }

    /** Вызывает LinkService: открыть доступ к этому телефону из сети */
    fun startLink() {
        if (server != null) return
        val s = LanServer(this)
        if (runCatching { s.start() }.isFailure) {
            messages.value = "Не удалось открыть доступ по сети"
            return
        }
        server = s
        discovery.announce = Beacon(deviceId, deviceName, "phone", s.port)
        linkOn.value = true
        updateDiscovery()
    }

    fun stopLink() {
        discovery.announce = null
        server?.stop()
        server = null
        linkOn.value = false
        updateDiscovery()
    }

    /** Предложить другому устройству сыграть наш текущий трек с этого же места. Вызывать из главного потока. */
    suspend fun sendTo(peer: Peer): String {
        val state = snapshot()
        val song = playback.song(state.trackId)
        if (!state.hasTrack || song == null) return "Передать можно трек из своей музыки или Яндекс Музыки"
        sendSong(peer, song, state.position)?.let { return it }
        follower.stop()
        player.pause()
        return "Играет на ${peer.name}"
    }

    /**
     * Включить на другом устройстве трек отсюда: свой или скачанный файл оно заберёт по билету,
     * трек Яндекса включит само по ссылке. null — включилось, иначе — что пошло не так.
     */
    suspend fun sendSong(peer: Peer, song: Song, position: Double, queueNext: Boolean? = null): String? {
        val command = songCommand(song, position) ?: return "Включите видимость в сети для передачи файла"
        val outgoing = if (queueNext == null) command else command.copy(
            cmd = if (command.cmd == "link") "queueLink" else "queueOpen", value = if (queueNext) 1.0 else 0.0)
        val ok = withContext(Dispatchers.IO) { client(peer).send(outgoing) }
        return when {
            ok -> null
            command.cmd == "link" -> "На ${peer.name} не вошли в Яндекс или оно не умеет играть его треки"
            else -> "Устройство не смогло включить трек"
        }
    }

    /** Другому устройству надо откуда-то взять файл: включаем видимость и ждём сервер */
    private suspend fun songCommand(song: Song, position: Double): Command? {
        return if (song.isYandex && store.download(song.ymId) == null) {
            val path = (if (song.albumId.isEmpty()) "" else "album/${song.albumId}/") + "track/${song.ymId}"
            Command("link", position, path, title = song.title, artist = song.artist)
        } else {
            val own = ensureLink() ?: return null
            Command("open", position, song.key, own.port, own.ticketFor(song.key), song.title, song.artist)
        }
    }

    suspend fun sendQueue(peer: Peer, list: List<Song>, index: Int): String? {
        val batch = list.take(50).map { songCommand(it, 0.0) ?: return "Не удалось передать файл" }
        val ok = withContext(Dispatchers.IO) { client(peer).send(Command("openList", value = index.toDouble(), items = batch)) }
        return when {
            !ok -> "Устройство не приняло очередь"
            list.size > 50 -> "Переданы первые 50 треков"
            else -> null
        }
    }

    private suspend fun ensureLink(): LanServer? {
        if (server == null) {
            runCatching { startForegroundService(Intent(this, LinkService::class.java)) }
            repeat(30) {
                if (server != null) return server
                delay(100)
            }
        }
        return server
    }

    // ---------- LanHost: вызывается из потоков сервера ----------

    private fun <T> onMain(block: () -> T): T = runBlocking(Dispatchers.Main) { block() }

    override fun state(): DeviceState = onMain { snapshot(withQueue = true) }

    override fun library(offset: Int, limit: Int): List<RemoteTrack> {
        val local = library.value
        val downloads = store.downloads.value
        val start = offset.coerceAtMost(local.size)
        val skip = (offset - start).coerceAtMost(downloads.size)
        val songs = local.subList(start, local.size).asSequence() + downloads.subList(skip, downloads.size).asSequence()
        return songs.take(limit).map { RemoteTrack(it.key, it.title, it.artist, it.duration) }.toList()
    }

    override fun command(command: Command, from: InetAddress): Boolean = onMain {
        when (command.cmd) {
            "play" -> { follower.stop(); resume(); true }
            "pause" -> { follower.stop(); player.pause(); true }
            "next" -> { next(); true }
            "prev" -> { previous(); true }
            "seek" -> { seek(command.value); true }
            "volume" -> { volume = command.value; true }
            "playId" -> {
                val list = shared()
                val index = list.indexOfFirst { it.key == command.id }
                play(list, index)
                index >= 0
            }
            "openList" -> {
                val songs = command.items.mapNotNull { sharedSong(it, from) }
                val index = command.value.toInt()
                if (index !in songs.indices || index.toDouble() != command.value || songs.size != command.items.size) false
                else {
                    player.shuffleModeEnabled = false
                    play(songs, index)
                    true
                }
            }
            "queuePlay", "queueRemove" -> {
                val index = future().find { it.second.id == command.id }?.first
                if (index != null) {
                    if (command.cmd == "queuePlay") playback.jumpTo(index) else playback.removeAt(index)
                }
                index != null
            }
            "queueLink" -> yandexTrack(command)
            "queueOpen", "open" -> open(command, from)
            "link" -> yandexTrack(command)
            "wave" -> (yandex.signedIn && Yandex.isWave(command.id)).also {
                if (it) {
                    follower.stop()
                    playback.playWave(command.id)
                }
            }
            "list" -> yandexList(command.id)
            else -> false
        }
    }

    private fun yandexTrack(c: Command): Boolean {
        val id = Regex("(?:album/[0-9]{1,12}/)?track/([0-9a-fA-F-]+)").matchEntire(c.id)?.groupValues?.get(1)?.takeIf { Yandex.trackId(it) } ?: return false
        if (!yandex.signedIn) return false
        if (c.cmd == "queueLink") {
            val track = Song.yandex(id, c.title, c.artist, "", 0.0, "", "")
            if (c.value == 1.0) playback.playNext(track) else playback.enqueue(track)
            return true
        }
        scope.launch {
            val song = runCatching { withContext(Dispatchers.IO) { yandex.track(id) } }.getOrNull()
                ?: return@launch run { messages.value = "Яндекс Музыка не дала трек" }
            play(listOf(song), 0)
            if (c.value >= 1) player.seekTo((c.value * 1000).toLong())
        }
        return true
    }

    private fun yandexList(kind: String): Boolean {
        if (!yandex.signedIn || !Regex("[0-9]{1,12}").matches(kind)) return false
        scope.launch {
            val songs = runCatching { withContext(Dispatchers.IO) { yandex.playlist(kind) } }.getOrNull().orEmpty()
            if (songs.isEmpty()) messages.value = "Яндекс Музыка не дала плейлист" else play(songs, 0)
        }
        return true
    }

    private fun sharedSong(c: Command, from: InetAddress): Song? {
        if (c.cmd == "link") {
            val id = Regex("(?:album/[0-9]{1,12}/)?track/([0-9a-fA-F-]+)").matchEntire(c.id)?.groupValues?.get(1) ?: return null
            if (!yandex.signedIn || !Yandex.trackId(id)) return null
            return Song.yandex(id, c.title, c.artist, "", 0.0, "", "")
        }
        if (c.cmd != "open" && c.cmd != "queueOpen") return null
        val safe = Regex("[A-Za-z0-9_-]{1,64}")
        if (c.port !in 1..65535 || !safe.matches(c.id) || !safe.matches(c.ticket)) return null
        val host = from.hostAddress ?: return null
        val base = "http://${if (':' in host) "[$host]" else host}:${c.port}"
        return Song(REMOTE_PREFIX + c.id, c.title, c.artist, uri = "$base/stream/${c.id}?ticket=${c.ticket}",
            cover = "$base/art/${c.id}?ticket=${c.ticket}")
    }

    private fun open(c: Command, from: InetAddress): Boolean {
        val song = sharedSong(c, from) ?: return false
        if (c.cmd == "queueOpen") {
            if (c.value == 1.0) playback.playNext(song) else playback.enqueue(song)
            return true
        }
        follower.stop()
        playback.receive(song, (c.value * 1000).toLong().coerceAtLeast(0))
        return true
    }

    override fun media(id: String): Media? {
        val song = shared(id) ?: return null
        if (song.isYandex) {
            val file = store.download(song.ymId) ?: return null
            return Media(file.length(), "audio/mpeg") { from -> FileInputStream(file).also { it.channel.position(from) } }
        }
        val uri = Uri.parse(song.uri)
        val length = runCatching { contentResolver.openFileDescriptor(uri, "r")?.use { it.statSize } }.getOrNull()
        if (length == null || length <= 0) return null
        return Media(length, song.mime) { from ->
            ParcelFileDescriptor.AutoCloseInputStream(contentResolver.openFileDescriptor(uri, "r")!!)
                .also { it.channel.position(from) }
        }
    }

    override fun art(id: String): ByteArray? {
        val song = shared(id) ?: return null
        val file = if (song.isYandex) store.download(song.ymId) ?: return null else null
        val retriever = MediaMetadataRetriever()
        return try {
            if (file != null) retriever.setDataSource(file.path) else retriever.setDataSource(this, Uri.parse(song.uri))
            retriever.embeddedPicture
        } catch (e: Exception) {
            null
        } finally {
            retriever.release()
        }
    }
}
