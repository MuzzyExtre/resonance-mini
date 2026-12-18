package com.resonance.player.player

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.ResolvingDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import com.resonance.player.data.Resume
import com.resonance.player.data.Song
import com.resonance.player.data.Store
import com.resonance.player.ym.Yandex
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.IOException

data class Sleep(val endsAt: Long = 0, val atTrackEnd: Boolean = false) {
    val active get() = endsAt > 0 || atTrackEnd
}

/**
 * Очередь, волна, лайки, скачивание и таймер сна. Всё, кроме сетевых запросов, — в главном потоке.
 */
class Playback(
    context: Context,
    private val scope: CoroutineScope,
    private val store: Store,
    private val yandex: Yandex,
    private val message: (String) -> Unit,
    private val onPlay: () -> Unit,
    private val onChange: () -> Unit,
) {
    /* ссылку на файл трека Яндекса узнаём в момент открытия — в потоке загрузки плеера */
    private val sources = ResolvingDataSource.Factory(DefaultDataSource.Factory(context)) { spec: DataSpec ->
        if (spec.uri.scheme != "ym") {
            spec
        } else {
            val id = spec.uri.host.orEmpty()
            val saved = store.download(id)
            val url = if (saved != null) Uri.fromFile(saved) else try {
                Uri.parse(yandex.streamUrl(id))
            } catch (e: IOException) {
                throw e
            } catch (e: Exception) {
                throw IOException("Яндекс не дал трек", e)
            }
            spec.buildUpon().setUri(url).build()
        }
    }

    val sound = SoundSettings(context)
    private val renderers = SoundRenderers(context, sound)
    val player: ExoPlayer = ExoPlayer.Builder(context, renderers)
        .setMediaSourceFactory(DefaultMediaSourceFactory(context).setDataSourceFactory(sources))
        .setAudioAttributes(
            AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MUSIC).build(),
            true,
        )
        .setHandleAudioBecomingNoisy(true)
        .setWakeMode(C.WAKE_MODE_NETWORK)
        .build().also(renderers::attach)

    private val known = HashMap<String, Song>()
    private var preferred: android.media.AudioDeviceInfo? = null
    val route = MutableStateFlow("Системный выход")
    fun chooseOutput(device: android.media.AudioDeviceInfo?) {
        preferred = device
        route.value = device?.productName?.toString() ?: "Системный выход"
        player.setPreferredAudioDevice(device)
        overlap.route(device)
    }

    val queue = MutableStateFlow<List<Song>>(emptyList())
    val current = MutableStateFlow<Song?>(null)
    val wave = MutableStateFlow("")
    val likes = MutableStateFlow<Set<String>>(emptySet())
    val dislikes = MutableStateFlow<Set<String>>(emptySet())
    val downloading = MutableStateFlow<Set<String>>(emptySet())
    val sleep = MutableStateFlow(Sleep())
    val shuffle = MutableStateFlow(false)
    val repeat = MutableStateFlow(Player.REPEAT_MODE_OFF)

    private var waveBatch = ""
    private var waveLoading = false
    private var waveTicket = 0
    private var failures = 0
    private var sleepJob: Job? = null

    private val overlap = Overlap(scope, player, sound, { sleep.value != Sleep() }) {
            val secondary = SoundRenderers(context, sound)
            ExoPlayer.Builder(context, secondary)
                .setAudioAttributes(player.audioAttributes, false)
                .setMediaSourceFactory(DefaultMediaSourceFactory(context).setDataSourceFactory(sources))
                .build().also(secondary::attach).apply { setPreferredAudioDevice(preferred) }
        }

    init {
        player.addListener(object : Player.Listener {
            override fun onEvents(player: Player, events: Player.Events) {
                if (events.containsAny(Player.EVENT_TIMELINE_CHANGED, Player.EVENT_MEDIA_ITEM_TRANSITION)) refresh()
                shuffle.value = player.shuffleModeEnabled
                repeat.value = player.repeatMode
                if (events.contains(Player.EVENT_IS_PLAYING_CHANGED)) {
                    if (player.isPlaying) failures = 0 else remember()
                }
                if (events.containsAny(Player.EVENT_MEDIA_ITEM_TRANSITION, Player.EVENT_IS_PLAYING_CHANGED)) onChange()
            }

            override fun onPositionDiscontinuity(old: Player.PositionInfo, new: Player.PositionInfo, reason: Int) {
                if (wave.value.isEmpty() || old.mediaItem?.mediaId == new.mediaItem?.mediaId) return
                val type = if (reason == Player.DISCONTINUITY_REASON_AUTO_TRANSITION) "trackFinished" else "skip"
                known[old.mediaItem?.mediaId]?.let { tellWave(type, it, old.positionMs / 1000.0) }
            }

            override fun onMediaItemTransition(item: androidx.media3.common.MediaItem?, reason: Int) {
                if (sleep.value.atTrackEnd && reason == Player.MEDIA_ITEM_TRANSITION_REASON_AUTO) {
                    this@Playback.player.pause()
                    sleep.value = Sleep()
                }
                if (item == null) return
                // очередь заменили чем-то посторонним (например, треком с другого устройства) — волна кончилась
                if (wave.value.isNotEmpty() && known[item.mediaId]?.isYandex != true) wave.value = ""
                if (wave.value.isNotEmpty()) {
                    known[item.mediaId]?.let { tellWave("trackStarted", it, 0.0) }
                    if (this@Playback.player.currentMediaItemIndex >= this@Playback.player.mediaItemCount - 2) moreWave()
                }
            }

            override fun onPlayerError(error: PlaybackException) {
                val title = current.value?.title ?: return
                message("Не получилось проиграть «$title»")
                // битый трек пропускаем, но не бесконечно: вдруг пропала сеть
                if (++failures < 4 && this@Playback.player.hasNextMediaItem()) {
                    this@Playback.player.seekToNextMediaItem()
                    this@Playback.player.prepare()
                }
            }
        })
        scope.launch {
            while (true) {
                delay(15_000)
                if (player.isPlaying) remember()
            }
        }
    }

    fun song(key: String?): Song? = known[key]

    fun receive(song: Song, position: Long) {
        wave.value = ""
        waveTicket++
        player.setMediaItem(remembered(listOf(song)).first(), position)
        player.prepare()
        player.play()
        refresh()
        onPlay()
    }

    private fun refresh() {
        queue.value = (0 until player.mediaItemCount).mapNotNull { known[player.getMediaItemAt(it).mediaId] }
        current.value = known[player.currentMediaItem?.mediaId]
    }

    private fun item(song: Song) = mediaItem(
        song.key, song.uri, song.title, song.artist,
        // обложку своего файла плеер достаёт из него сам
        if (song.isYandex || song.key.startsWith(REMOTE_PREFIX)) song.coverUrl(400).ifEmpty { null } else null,
    )

    private fun remembered(songs: List<Song>) = songs.map { known[it.key] = it; item(it) }

    // ---------- очередь ----------

    fun play(songs: List<Song>, index: Int) {
        if (index !in songs.indices) return
        wave.value = ""
        waveTicket++
        start(songs, index)
    }

    private fun start(songs: List<Song>, index: Int) {
        failures = 0
        player.setMediaItems(remembered(songs), index, 0)
        player.prepare()
        player.play()
        refresh()
        onPlay()
    }

    fun shufflePlay(songs: List<Song>) {
        if (songs.isEmpty()) return
        player.shuffleModeEnabled = true
        play(songs, songs.indices.random())
    }

    fun playNext(song: Song) {
        if (player.mediaItemCount == 0) return play(listOf(song), 0)
        player.addMediaItem(player.currentMediaItemIndex + 1, remembered(listOf(song))[0])
        message("Сыграет следующим")
    }

    fun enqueue(song: Song) {
        if (player.mediaItemCount == 0) return play(listOf(song), 0)
        player.addMediaItem(remembered(listOf(song))[0])
        message("Добавлено в очередь")
    }

    fun jumpTo(index: Int) {
        if (index !in 0 until player.mediaItemCount) return
        player.seekTo(index, 0)
        player.prepare()
        player.play()
        onPlay()
    }

    fun removeAt(index: Int) {
        if (index in 0 until player.mediaItemCount) player.removeMediaItem(index)
    }

    fun toggleShuffle() {
        player.shuffleModeEnabled = !player.shuffleModeEnabled
    }

    fun cycleRepeat() {
        player.repeatMode = when (player.repeatMode) {
            Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
            Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
            else -> Player.REPEAT_MODE_OFF
        }
    }

    // ---------- где остановились ----------

    private fun remember() {
        val songs = queue.value.filterNot { it.key.startsWith(REMOTE_PREFIX) }
        val index = songs.indexOfFirst { it.key == player.currentMediaItem?.mediaId }
        if (index < 0) return
        // длинную очередь целиком не пишем — только то, что рядом
        val from = (index - 100).coerceAtLeast(0)
        val resume = Resume(songs.subList(from, minOf(songs.size, from + 300)), index - from, player.currentPosition)
        scope.launch(Dispatchers.IO) { synchronized(store) { store.saveResume(resume) } }
    }

    fun restore() {
        if (player.mediaItemCount > 0) return
        val resume = store.resume() ?: return
        player.setMediaItems(remembered(resume.songs), resume.index, resume.positionMs)
        refresh()
    }

    // ---------- волна ----------

    fun playWave(station: String) {
        val ticket = ++waveTicket
        scope.launch {
            val batch = io { yandex.waveTracks(station) } ?: return@launch
            if (ticket != waveTicket) return@launch
            if (batch.songs.isEmpty()) return@launch message("Яндекс Музыка не дала волну")
            player.shuffleModeEnabled = false
            player.repeatMode = Player.REPEAT_MODE_OFF
            wave.value = station
            waveBatch = batch.batch
            tellWave("radioStarted", null, 0.0)
            start(batch.songs, 0)
        }
    }

    private fun moreWave() {
        val station = wave.value
        if (waveLoading || station.isEmpty()) return
        waveLoading = true
        scope.launch {
            val after = queue.value.lastOrNull()?.ymId.orEmpty()
            val batch = io { yandex.waveTracks(station, after) }
            waveLoading = false
            if (batch == null || wave.value != station) return@launch
            val have = queue.value.map { it.key }.toSet()
            player.addMediaItems(remembered(batch.songs.filter { it.key !in have }))
            if (batch.batch.isNotEmpty()) waveBatch = batch.batch
        }
    }

    private fun tellWave(type: String, song: Song?, played: Double) {
        val station = wave.value
        val batch = waveBatch
        scope.launch(Dispatchers.IO) { runCatching { yandex.waveFeedback(station, batch, type, song, played) } }
    }

    // ---------- лайки ----------

    fun loadRated() {
        if (!yandex.signedIn) return
        scope.launch {
            io { yandex.rated("likes") }?.let { likes.value = it }
            io { yandex.rated("dislikes") }?.let { dislikes.value = it }
        }
    }

    fun clearRated() {
        likes.value = emptySet()
        dislikes.value = emptySet()
    }

    /** kind: likes или dislikes; повторное нажатие снимает отметку */
    fun rate(song: Song, kind: String) {
        if (!song.isYandex) return
        val set = if (kind == "likes") likes else dislikes
        val on = song.ymId !in set.value
        scope.launch {
            io { yandex.rate(song.ymId, kind, on) } ?: return@launch
            set.update { if (on) it + song.ymId else it - song.ymId }
            if (on) (if (kind == "likes") dislikes else likes).update { it - song.ymId }
            // после дизлайка сразу следующий трек
            if (on && kind == "dislikes" && current.value?.key == song.key) player.seekToNextMediaItem()
        }
    }

    // ---------- скачивание ----------

    fun download(songs: List<Song>) {
        val wanted = songs.filter { it.isYandex && store.download(it.ymId) == null && it.key !in downloading.value }
        if (wanted.isEmpty()) return message("Всё уже скачано")
        downloading.update { it + wanted.map { s -> s.key } }
        scope.launch {
            var failed = 0
            for (song in wanted) {
                val ok = io { yandex.download(song.ymId, java.io.File(store.downloadsDir, "${song.ymId}.mp3")) }
                if (ok != null) store.addDownload(song) else failed++
                downloading.update { it - song.key }
            }
            message(if (failed == 0) "Скачано: ${wanted.size}" else "Не скачалось: $failed из ${wanted.size}")
        }
    }

    // ---------- таймер сна ----------

    fun sleepIn(minutes: Int) {
        sleepJob?.cancel()
        if (minutes <= 0) {
            sleep.value = Sleep()
            return
        }
        sleep.value = Sleep(endsAt = SystemClock.elapsedRealtime() + minutes * 60_000L)
        sleepJob = scope.launch {
            delay(minutes * 60_000L - 4000)
            for (step in 39 downTo 0) {
                player.volume = step / 40f
                delay(100)
            }
            player.pause()
            player.volume = 1f
            sleep.value = Sleep()
        }.also { job -> job.invokeOnCompletion { player.volume = 1f } }
    }

    fun sleepAtTrackEnd() {
        sleepJob?.cancel()
        sleep.value = Sleep(atTrackEnd = true)
    }

    private suspend fun <T> io(block: () -> T): T? = try {
        withContext(Dispatchers.IO) { block() }
    } catch (e: kotlinx.coroutines.CancellationException) {
        throw e
    } catch (e: Exception) {
        message(e.message ?: "Нет связи")
        null
    }
}
