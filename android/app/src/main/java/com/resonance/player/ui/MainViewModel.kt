package com.resonance.player.ui

import android.app.Application
import android.content.Intent
import android.graphics.Bitmap
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.PlaybackState
import android.net.Uri
import android.os.SystemClock
import androidx.compose.runtime.mutableStateListOf
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.resonance.player.ResonanceApp
import com.resonance.player.data.Song
import com.resonance.player.data.yandexImage
import com.resonance.player.lyrics.Lyrics
import com.resonance.player.lyrics.LyricsBook
import com.resonance.player.net.Command
import com.resonance.player.net.DEFAULT_PORT
import com.resonance.player.net.DeviceState
import com.resonance.player.net.Peer
import com.resonance.player.net.RemoteTrack
import com.resonance.player.net.WrongCode
import com.resonance.player.player.LinkService
import com.resonance.player.ym.LIKED_KIND
import com.resonance.player.ym.StationMusic
import com.resonance.player.ym.WaveGroup
import com.resonance.player.ym.YmList
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.IOException

/** Открытое на пульте устройство */
data class Remote(
    val peer: Peer,
    val needCode: Boolean = false,
    val state: DeviceState? = null,
    val library: List<RemoteTrack> = emptyList(),
    val error: String? = null,
)

/** Открытый список треков */
sealed interface Source {
    data object All : Source
    data object Saved : Source
    data object Queue : Source
    data class Folder(val path: String) : Source
    data class Local(val name: String) : Source
    data class Yandex(val kind: String, val title: String, val cover: String = "") : Source
}

/** Открытый раздел; пустой стек — библиотека */
sealed interface Page {
    data class Songs(val source: Source) : Page
    data object Folders : Page
    data object Waves : Page
    data object Devices : Page
    data object Settings : Page
}

/** Где играет: этот телефон, Станция, другой плеер на телефоне или Resonance на другом устройстве */
sealed interface Place {
    data object Phone : Place
    data object Station : Place
    data class App(val id: String, val title: String) : Place

    /** Устройство из сети; то же самое, пока тот же id, — адрес и время маяка меняются */
    class Device(val peer: Peer) : Place {
        override fun equals(other: Any?) = other is Device && other.peer.id == peer.id
        override fun hashCode() = peer.id.hashCode()
    }
}

/** Что играет сейчас, где бы ни играло */
data class Now(
    val place: Place = Place.Phone,
    val placeName: String = "Этот телефон",
    val key: String = "",
    val hasTrack: Boolean = false,
    val playing: Boolean = false,
    val title: String = "",
    val artist: String = "",
    val duration: Double = 0.0,
    val position: Double = 0.0,
    val song: Song? = null,
    val cover: String = "",
    val art: Bitmap? = null,
    /** Соседи в очереди этого телефона — к ним ведёт свайп */
    val before: Song? = null,
    val after: Song? = null,
)

data class Account(val signedIn: Boolean, val login: String = "", val link: String? = null, val note: String = "")

/** Список из Яндекса: null — загружается */
data class Loaded(val songs: List<Song>? = null, val error: String? = null)

class MainViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as ResonanceApp
    val playback = app.playback

    val songs = app.songs
    val playlists = app.store.playlists
    val downloads = app.store.downloads
    val peers = app.discovery.peers
    val linkOn = app.linkOn
    val following = app.follower.following
    val messages = app.messages
    val station = app.station.state
    val remote = MutableStateFlow<Remote?>(null)

    /** Что играет на устройстве, которым управляем из плеера */
    val device = MutableStateFlow<DeviceState?>(null)
    private var deviceAt = 0L
    private var deviceJob: Job? = null
    private val deviceNudge = Channel<Unit>(Channel.CONFLATED)
    private var useAfterPair: Peer? = null
    val offset = MutableStateFlow(app.follower.offsetMs)

    val account = MutableStateFlow(Account(app.yandex.signedIn, app.yandex.login))
    val ymLists = MutableStateFlow<List<YmList>>(emptyList())
    val waves = MutableStateFlow<List<WaveGroup>>(emptyList())
    val ymSongs = MutableStateFlow(Loaded())
    val found = MutableStateFlow(Loaded(emptyList()))
    val lyrics = MutableStateFlow<Lyrics?>(null)
    val query = MutableStateFlow("")
    val place = MutableStateFlow<Place>(Place.Phone)
    val visibleQueue = combine(place, device, playback.queue) { target, state, local ->
        if (target !is Place.Device) local else state?.queue.orEmpty().map {
            Song("queue:" + it.id, it.title, it.artist, duration = it.duration, uri = "")
        }
    }.stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    fun queueSong(song: Song, first: Boolean) {
        val peer = (place.value as? Place.Device)?.peer
        if (peer == null) {
            if (first) playback.playNext(song) else playback.enqueue(song)
            return
        }
        if (song.key.startsWith("queue:")) return
        deviceQueue = emptyList()
        report { app.sendSong(peer, song, 0.0, first).also { deviceNudge.trySend(Unit) } }
    }

    fun removeQueued(index: Int, song: Song) {
        if (place.value is Place.Device) {
            if (song.key.startsWith("queue:")) onDevice("queueRemove", id = song.key.removePrefix("queue:"))
        } else if (!song.key.startsWith("queue:")) playback.removeAt(index)
    }

    /** Разделы, из которых можно вернуться назад */
    val pages = mutableStateListOf<Page>()

    /** Нажали кнопку — показываем сразу, не дожидаясь следующего опроса */
    private val nudge = Channel<Unit>(Channel.CONFLATED)

    private var artKey = ""
    private var art: Bitmap? = null

    /** Обновляется, пока экран открыт */
    val now = flow {
        while (true) {
            emit(look())
            withTimeoutOrNull(250) { nudge.receive() }
        }
    }.stateIn(viewModelScope, SharingStarted.WhileSubscribed(), Now())

    private var polling: Job? = null
    private var loading: Job? = null
    private var searching: Job? = null
    private var logging: Job? = null
    private var lyricsJob: Job? = null

    init {
        loadYandex()
    }

    // ---------- что играет ----------

    private fun look(): Now = when (val p = place.value) {
        Place.Phone -> {
            val s = app.snapshot()
            val song = playback.song(s.trackId)
            val cover = song?.coverUrl(600) ?: app.player.currentMediaItem?.mediaMetadata?.artworkUri?.toString().orEmpty()
            Now(
                p, "Этот телефон", s.trackId, s.hasTrack, s.playing, s.title, s.artist, s.duration, s.position, song, cover,
                before = songAt(app.player.previousMediaItemIndex), after = songAt(app.player.nextMediaItemIndex),
            )
        }
        Place.Station -> {
            val s = station.value
            val song = if (Regex("[0-9]{1,12}").matches(s.trackId)) {
                Song.yandex(s.trackId, s.title, s.artist, "", s.duration, s.cover, "")
            } else {
                null
            }
            Now(
                p, s.label, song?.key.orEmpty(), s.hasTrack, s.playing, s.title, s.artist, s.duration,
                s.position(SystemClock.elapsedRealtime()), song, yandexImage(s.cover, 600),
            )
        }
        is Place.Device -> {
            val s = device.value
            if (s == null) {
                Now(p, p.peer.name)
            } else {
                var position = s.position
                if (s.playing) position += (SystemClock.elapsedRealtime() - deviceAt) / 1000.0
                if (s.duration > 0) position = position.coerceAtMost(s.duration)
                Now(
                    p, s.name.ifEmpty { p.peer.name }, "${p.peer.id}|${s.trackId}", s.hasTrack, s.playing, s.title, s.artist,
                    s.duration, position, null, coverOf(p.peer, s),
                )
            }
        }
        is Place.App -> {
            val controller = app.players.find(p.id)
            if (controller != null) {
                other(p, controller)
            } else {
                // тот плеер закрыли
                place.value = Place.Phone
                look()
            }
        }
    }

    /** Обложка трека на устройстве: Яндекса — из интернета, своего файла — с самого устройства */
    fun coverOf(peer: Peer, s: DeviceState): String =
        s.cover.ifEmpty { if (s.hasTrack && s.stream) app.client(peer).artUrl(s.trackId) else "" }

    private fun songAt(index: Int): Song? =
        if (index in 0 until app.player.mediaItemCount) playback.song(app.player.getMediaItemAt(index).mediaId) else null

    private fun other(p: Place.App, c: MediaController): Now {
        val meta = c.metadata ?: return Now(p, p.title)
        val state = c.playbackState
        val playing = state?.state == PlaybackState.STATE_PLAYING
        val title = meta.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        val artist = meta.getString(MediaMetadata.METADATA_KEY_ARTIST).orEmpty()
        // обложка приходит новой картинкой на каждый запрос — держим одну на трек
        val key = "${p.id}|$title|$artist"
        if (key != artKey || art == null) {
            artKey = key
            art = meta.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART) ?: meta.getBitmap(MediaMetadata.METADATA_KEY_ART)
        }
        val duration = meta.getLong(MediaMetadata.METADATA_KEY_DURATION).coerceAtLeast(0) / 1000.0
        var position = (state?.position ?: 0).coerceAtLeast(0) / 1000.0
        if (state != null && playing) {
            position += (SystemClock.elapsedRealtime() - state.lastPositionUpdateTime) / 1000.0 * state.playbackSpeed
        }
        if (duration > 0) position = position.coerceIn(0.0, duration)
        return Now(p, p.title, key, title.isNotEmpty(), playing, title, artist, duration, position, art = art)
    }

    fun otherPlayers(): List<Place.App> = app.players.all().map { Place.App(it.packageName, app.players.title(it.packageName)) }
    val playersAllowed get() = app.players.allowed

    private fun controls(): MediaController.TransportControls? =
        (place.value as? Place.App)?.let { app.players.find(it.id)?.transportControls }

    private fun onStation(done: Boolean) {
        if (!done) messages.value = "Колонка не подключена"
    }

    fun toggle() {
        val playing = now.value.playing
        when (place.value) {
            Place.Phone -> app.toggle()
            Place.Station -> onStation(app.station.command(if (playing) "stop" else "play"))
            is Place.App -> controls()?.run { if (playing) pause() else play() }
            is Place.Device -> {
                // показываем сразу, не дожидаясь ответа по сети
                foresee { it.copy(playing = !playing, position = now.value.position) }
                onDevice(if (playing) "pause" else "play")
            }
        }
        nudge.trySend(Unit)
    }

    fun next() {
        when (place.value) {
            Place.Phone -> app.next()
            Place.Station -> onStation(app.station.command("next"))
            is Place.App -> controls()?.skipToNext()
            is Place.Device -> if (ours(device.value)) sendAt((queueAt + 1) % deviceQueue.size) else onDevice("next")
        }
        nudge.trySend(Unit)
    }

    fun previous() {
        when (place.value) {
            Place.Phone -> app.previous()
            Place.Station -> onStation(app.station.command("prev"))
            is Place.App -> controls()?.skipToPrevious()
            is Place.Device -> when {
                !ours(device.value) -> onDevice("prev")
                // как кнопка у телефона: сначала к началу трека
                now.value.position > 3 -> seek(0.0)
                else -> sendAt((queueAt - 1 + deviceQueue.size) % deviceQueue.size)
            }
        }
        nudge.trySend(Unit)
    }

    /** Свайп назад — всегда к предыдущему треку, а не к началу этого, как кнопка */
    fun previousTrack() {
        if (place.value is Place.Device && ours(device.value)) {
            return sendAt((queueAt - 1 + deviceQueue.size) % deviceQueue.size)
        }
        if (place.value != Place.Phone) return previous()
        app.follower.stop()
        app.player.seekToPreviousMediaItem()
        nudge.trySend(Unit)
    }

    fun seek(seconds: Double) {
        when (place.value) {
            Place.Phone -> app.seek(seconds)
            Place.Station -> onStation(app.station.seek(seconds))
            is Place.App -> controls()?.seekTo((seconds * 1000).toLong())
            is Place.Device -> {
                foresee { it.copy(position = seconds) }
                onDevice("seek", seconds)
            }
        }
        nudge.trySend(Unit)
    }

    // ---------- включить ----------

    fun rescan() = app.rescan()

    private fun here() {
        place.value = Place.Phone
        // чужой плеер остановится сам: Android отдаст звук нам
    }

    fun play(list: List<Song>, index: Int) {
        val song = list.getOrNull(index) ?: return
        if (place.value == Place.Station && song.isYandex) return onStation(app.station.play(StationMusic("track", song.ymId)))
        if (place.value is Place.Device) return playOnDevice(list, song)
        here()
        app.play(list, index)
    }

    /** Большая кнопка раздела. Плейлист Яндекса на Станцию уходит целиком. */
    fun playAll(source: Source, list: List<Song>) {
        if (place.value == Place.Station && source is Source.Yandex) return stationPlaylist(source.kind)
        if (place.value is Place.Device && source is Source.Yandex && Regex("[0-9]{1,12}").matches(source.kind)) {
            return onDevice("list", id = source.kind)
        }
        if (source == Source.Queue) {
            if (place.value is Place.Device) return toggle()
            here()
            return app.toggle()
        }
        play(list, 0)
    }

    fun jumpTo(index: Int, song: Song? = null) {
        if (place.value is Place.Device) {
            if (song != null && song.key.startsWith("queue:")) onDevice("queuePlay", id = song.key.removePrefix("queue:"))
            return
        }
        if (song?.key?.startsWith("queue:") == true) return
        here()
        app.follower.stop()
        playback.jumpTo(index)
    }

    fun shuffle(list: List<Song>) {
        if (place.value is Place.Device) return play(list, list.indices.randomOrNull() ?: return)
        here()
        app.follower.stop()
        playback.shufflePlay(list)
    }

    fun wave(id: String) {
        if (place.value == Place.Station) return onStation(app.station.play(StationMusic("radio", id)))
        if (place.value is Place.Device) return onDevice("wave", id = id)
        here()
        app.follower.stop()
        playback.playWave(id)
    }

    fun rate(song: Song, kind: String) {
        val disliked = kind == "dislikes" && song.ymId !in playback.dislikes.value
        playback.rate(song, kind)
        if (disliked && place.value == Place.Station && now.value.key == song.key) app.station.command("next")
    }

    // ---------- Станция ----------

    fun stationWave(id: String) {
        place.value = Place.Station
        wave(id)
    }

    fun stationPlaylist(kind: String) {
        place.value = Place.Station
        viewModelScope.launch {
            try {
                val uid = io { app.yandex.uid() }
                onStation(app.station.play(StationMusic("playlist", "$uid:$kind")))
            } catch (e: Exception) {
                messages.value = describe(e)
            }
        }
    }

    fun stationLink(text: String) {
        viewModelScope.launch {
            try {
                val music = io { app.station.fromLink(text) }
                if (music == null) {
                    messages.value = "Скопируйте ссылку на трек, альбом или плейлист Яндекс Музыки"
                } else {
                    place.value = Place.Station
                    onStation(app.station.play(music))
                }
            } catch (e: Exception) {
                messages.value = describe(e)
            }
        }
    }

    fun stationVolume(value: Double) = onStation(app.station.setVolume(value))

    /** Трек с телефона — на Станцию, с того же места */
    fun toStation() {
        val state = app.snapshot()
        val song = playback.song(state.trackId)
        if (song == null || !song.isYandex) {
            messages.value = "На Станцию можно перенести только трек Яндекс Музыки"
            return
        }
        messages.value = "Переношу на Станцию…"
        viewModelScope.launch {
            val problem = app.station.transfer(song.ymId, state.position) {
                app.player.pause()
                place.value = Place.Station
            }
            messages.value = problem ?: "Играет на Станции"
        }
    }

    // ---------- плейлисты и сеть ----------

    fun createPlaylist(name: String) = app.store.createPlaylist(name)
    fun deletePlaylist(name: String) = app.store.deletePlaylist(name)
    fun addTo(name: String, song: Song) {
        app.store.addTo(name, song)
        messages.value = "Добавлено в «$name»"
    }
    fun removeFrom(name: String, song: Song) = app.store.removeFrom(name, song)
    fun removeDownload(song: Song) = app.store.removeDownload(song)

    fun setLink(on: Boolean) {
        val intent = Intent(app, LinkService::class.java)
        if (on) app.startForegroundService(intent) else app.stopService(intent)
    }

    fun setOffset(ms: Int) {
        app.setOffset(ms)
        offset.value = ms
    }

    // ---------- Яндекс ----------

    private suspend fun <T> io(block: () -> T): T = withContext(Dispatchers.IO) { block() }

    private fun describe(e: Exception): String {
        if (e is CancellationException) throw e
        return e.message ?: "Нет связи с Яндексом"
    }

    fun loadYandex() {
        if (!app.yandex.signedIn) return
        viewModelScope.launch {
            try {
                ymLists.value = io { app.yandex.lists() }
                waves.value = io { app.yandex.waveGroups() }
            } catch (e: Exception) {
                messages.value = describe(e)
            }
        }
    }

    /** Начать вход: ссылку открыть в браузере; пока она открыта, ждём подтверждения */
    fun signIn() {
        logging?.cancel()
        logging = viewModelScope.launch {
            try {
                account.value = Account(false, note = "Получаю ссылку…")
                val session = io { app.yandex.startLogin() }
                account.value = Account(false, link = session.link)
                repeat(120) {
                    delay(2000)
                    val done = try {
                        io { app.yandex.checkLogin(session) }
                    } catch (e: IOException) {
                        account.update { it.copy(note = e.message.orEmpty()) }
                        false
                    }
                    if (done) {
                        account.value = Account(true, app.yandex.login)
                        messages.value = "Вошли в Яндекс"
                        playback.loadRated()
                        loadYandex()
                        app.station.start()
                        return@launch
                    }
                }
                account.value = Account(false, note = "Ссылка устарела — получите новую")
            } catch (e: Exception) {
                account.value = Account(false, note = describe(e))
            }
        }
    }

    fun cancelSignIn() {
        logging?.cancel()
        account.value = Account(app.yandex.signedIn, app.yandex.login)
    }

    fun signOut() {
        logging?.cancel()
        app.station.stop()
        if (place.value == Place.Station) place.value = Place.Phone
        app.yandex.logout()
        playback.clearRated()
        ymLists.value = emptyList()
        waves.value = emptyList()
        found.value = Loaded(emptyList())
        account.value = Account(false)
    }

    fun openYandex(source: Source.Yandex) {
        loading?.cancel()
        ymSongs.value = Loaded()
        loading = viewModelScope.launch {
            ymSongs.value = try {
                Loaded(io { app.yandex.playlist(source.kind) })
            } catch (e: Exception) {
                Loaded(emptyList(), describe(e))
            }
        }
    }

    fun liked() = Page.Songs(Source.Yandex(LIKED_KIND, "Мне нравится"))

    /** Поиск по Яндекс Музыке — с паузой, чтобы не спрашивать на каждую букву */
    fun search(text: String) {
        query.value = text
        searching?.cancel()
        if (text.trim().length < 2 || !app.yandex.signedIn) {
            found.value = Loaded(emptyList())
            return
        }
        searching = viewModelScope.launch {
            delay(500)
            found.value = Loaded()
            found.value = try {
                Loaded(io { app.yandex.search(text.trim()) })
            } catch (e: Exception) {
                Loaded(emptyList(), describe(e))
            }
        }
    }

    fun loadLyrics(artist: String, title: String, duration: Double) {
        lyricsJob?.cancel()
        lyrics.value = null
        lyricsJob = viewModelScope.launch {
            lyrics.value = io { LyricsBook.find(artist, title, duration) } ?: Lyrics()
        }
    }

    // ---------- пульт ----------

    /** Адрес вручную — если поиск не видит устройство (гостевой Wi-Fi, VPN) */
    fun addManual(address: String) {
        val match = Regex("\\s*([0-9]{1,3}(?:\\.[0-9]{1,3}){3})(?::([0-9]{1,5}))?\\s*").matchEntire(address)
        val port = match?.groupValues?.get(2)?.ifEmpty { null }?.toInt() ?: DEFAULT_PORT
        if (match == null || port !in 1..65535) {
            messages.value = "Введите адрес вида 192.168.1.10"
            return
        }
        val host = match.groupValues[1]
        open(Peer("manual:$host", host, "", host, port, 0))
    }

    /** Кода нет — подключаемся сразу; старая версия ответит 401, и тогда один раз спросим её код */
    fun open(peer: Peer) {
        remote.value = Remote(peer)
        poll(peer)
    }

    fun pair(code: String) {
        val peer = remote.value?.peer ?: return
        app.savePeerCode(peer.id, code.trim())
        remote.value = Remote(peer)
        poll(peer)
        // код спрашивали ради «где играет» — сразу туда
        if (useAfterPair?.id == peer.id) useDevice(peer)
    }

    // ---------- другое устройство в плеере ----------

    /** Управлять из плеера устройством из сети — сразу, без кода */
    fun useDevice(peer: Peer) {
        useAfterPair = null
        if (place.value != Place.Device(peer)) device.value = null
        place.value = Place.Device(peer)
        watchDevice(peer)
    }

    private fun watchDevice(peer: Peer) {
        deviceJob?.cancel()
        deviceJob = viewModelScope.launch {
            val client = app.client(peer)
            var fails = 0
            while (place.value == Place.Device(peer)) {
                try {
                    val state = io { client.state() }
                    device.value = state
                    if (!state.queue.isNullOrEmpty()) deviceQueue = emptyList()
                    deviceAt = SystemClock.elapsedRealtime()
                    fails = 0
                    checkEnd(state)
                } catch (e: WrongCode) {
                    // старая версия: один раз спрашиваем её код, после него вернёмся сюда
                    app.savePeerCode(peer.id, null)
                    place.value = Place.Phone
                    useAfterPair = peer
                    if (pages.lastOrNull() != Page.Devices) pages += Page.Devices
                    remote.value = Remote(peer, needCode = true, error = e.message)
                    return@launch
                } catch (e: IOException) {
                    // несколько секунд без связи — нормально для Wi-Fi, долго — устройство ушло
                    if (++fails >= 8) {
                        messages.value = "Нет связи с ${peer.name}"
                        place.value = Place.Phone
                        return@launch
                    }
                } catch (e: org.json.JSONException) {
                    fails++
                }
                withTimeoutOrNull(1000) { deviceNudge.receive() }
            }
        }
    }

    /** Показать ожидаемое состояние до ответа устройства */
    private fun foresee(change: (DeviceState) -> DeviceState) {
        device.update { it?.let(change) }
        deviceAt = SystemClock.elapsedRealtime()
    }

    private fun onDevice(cmd: String, value: Double = 0.0, id: String = "") {
        val peer = (place.value as? Place.Device)?.peer ?: return
        report {
            val ok = io { app.client(peer).send(Command(cmd, value, id)) }
            deviceNudge.trySend(Unit)
            when {
                ok -> null
                cmd == "wave" || cmd == "list" -> "На ${peer.name} не вошли в Яндекс или оно такое не умеет"
                else -> "${peer.name} не смогло выполнить команду"
            }
        }
    }

    fun deviceVolume(value: Double) {
        foresee { it.copy(volume = value) }
        onDevice("volume", value)
    }

    private fun toDevice(song: Song) {
        val peer = (place.value as? Place.Device)?.peer ?: return
        report { app.sendSong(peer, song, 0.0).also { deviceNudge.trySend(Unit) } }
    }

    // ---------- плейлист на другом устройстве ----------
    // Для старых версий без общей очереди отправляем по одному треку.

    private var deviceQueue: List<Song> = emptyList()
    private var queueAt = 0
    private var queuePeer = ""
    private var lastPosition = 0.0
    private var endedKey = ""

    /** То, что устройство сможет сыграть: свои файлы, скачанное и треки Яндекса с номером или UUID */
    private fun sendable(song: Song) = !song.isYandex || com.resonance.player.ym.Yandex.trackId(song.ymId)

    private fun playOnDevice(list: List<Song>, song: Song) {
        val peer = (place.value as? Place.Device)?.peer ?: return
        val queue = list.filter(::sendable)
        val at = queue.indexOfFirst { it.key == song.key }
        if (at < 0) {
            deviceQueue = emptyList()
            return toDevice(song)
        }
        if (device.value?.queue != null && queue.size in 2..50) {
            deviceQueue = emptyList()
            report { app.sendQueue(peer, queue, at).also { deviceNudge.trySend(Unit) } }
            return
        }
        deviceQueue = queue
        queuePeer = peer.id
        sendAt(at)
    }

    private fun sendAt(index: Int) {
        val peer = (place.value as? Place.Device)?.peer ?: return
        val song = deviceQueue.getOrNull(index) ?: return
        queueAt = index
        lastPosition = 0.0
        // показываем новый трек сразу, опрос поправит
        foresee { it.copy(hasTrack = true, title = song.title, artist = song.artist, position = 0.0, duration = song.duration, cover = "", trackId = "") }
        nudge.trySend(Unit)
        report { app.sendSong(peer, song, 0.0).also { deviceNudge.trySend(Unit) } }
    }

    /** На устройстве играет трек из нашей очереди; включили там своё — уже нет */
    private fun ours(s: DeviceState?): Boolean {
        val peer = (place.value as? Place.Device)?.peer ?: return false
        val song = deviceQueue.getOrNull(queueAt) ?: return false
        return s != null && peer.id == queuePeer && s.title.trim().equals(song.title.trim(), ignoreCase = true)
    }

    /** Трек на устройстве доиграл — следующий из очереди; после последнего — тишина */
    private fun checkEnd(s: DeviceState) {
        if (!ours(s)) return
        val d = s.duration
        // ПК после конца трека может вернуть позицию в начало — тогда смотрим на прошлую позицию
        val ended = !s.playing && d > 0 && (s.position >= d - 1.5 || (lastPosition >= d - 4 && s.position < 1.5))
        if (!ended) {
            lastPosition = s.position
            return
        }
        val key = "$queueAt|${s.title}"
        if (key == endedKey) return
        endedKey = key
        if (queueAt + 1 < deviceQueue.size) sendAt(queueAt + 1)
    }

    /** Трек с телефона — на устройство с того же места, дальше управляем им */
    fun moveToDevice(peer: Peer) {
        report {
            val state = app.snapshot()
            val song = playback.song(state.trackId) ?: return@report "Перенести можно трек из своей музыки или Яндекс Музыки"
            app.sendSong(peer, song, state.position) ?: run {
                app.follower.stop()
                app.player.pause()
                useDevice(peer)
                "Играет на ${peer.name}"
            }
        }
    }

    fun close() {
        polling?.cancel()
        remote.value = null
    }

    private fun poll(peer: Peer) {
        polling?.cancel()
        polling = viewModelScope.launch {
            val client = app.client(peer)
            var libraryLoaded = false
            while (true) {
                try {
                    val state = io { client.state() }
                    remote.update { it?.copy(state = state, error = null) }
                    if (!libraryLoaded) {
                        val library = io { client.library() }
                        libraryLoaded = true
                        remote.update { it?.copy(library = library) }
                    }
                } catch (e: WrongCode) {
                    app.savePeerCode(peer.id, null)
                    remote.update { it?.copy(needCode = true, error = e.message) }
                    return@launch
                } catch (e: IOException) {
                    remote.update { it?.copy(error = "Нет связи: ${e.message}") }
                } catch (e: org.json.JSONException) {
                    remote.update { it?.copy(error = "Непонятный ответ — это точно Resonance?") }
                }
                delay(1000)
            }
        }
    }

    private fun report(block: suspend () -> String?) {
        viewModelScope.launch {
            try {
                block()?.let { messages.value = it }
            } catch (e: IOException) {
                messages.value = e.message ?: "Нет связи с устройством"
            }
        }
    }

    fun command(cmd: String, value: Double = 0.0, id: String = "") {
        val peer = remote.value?.peer ?: return
        report {
            val ok = io { app.client(peer).send(Command(cmd, value, id)) }
            if (ok) null else "Устройство не смогло выполнить команду"
        }
    }

    fun listenTogether() {
        val peer = remote.value?.peer ?: return
        here()
        app.follower.start(peer.id, remote.value?.state?.name?.ifEmpty { null } ?: peer.name, app.client(peer))
    }

    fun stopListening() {
        app.follower.stop()
        app.player.pause()
    }

    /** Забрать музыку с того устройства: играет здесь с того же места, там — пауза */
    fun takeHere() {
        val peer = remote.value?.peer ?: return
        val state = remote.value?.state ?: return
        if (!state.hasTrack || !state.stream) {
            messages.value = "Этот трек по сети не передаётся"
            return
        }
        val client = app.client(peer)
        here()
        app.follower.stop()
        app.playStream(client, state)
        report {
            io { client.send(Command("pause")) }
            null
        }
    }

    fun sendThere() {
        val peer = remote.value?.peer ?: return
        report { app.sendTo(peer) }
    }

    fun link(song: Song?, title: String, artist: String): String = if (song != null && song.isYandex) {
        "https://music.yandex.ru/" + (if (song.albumId.isEmpty()) "" else "album/${song.albumId}/") + "track/${song.ymId}"
    } else {
        "https://music.yandex.ru/search?text=" + Uri.encode("$artist $title")
    }
}
