package com.resonance.player.player

import android.os.SystemClock
import androidx.media3.common.Player
import androidx.media3.exoplayer.ExoPlayer
import com.resonance.player.net.Correction
import com.resonance.player.net.LanClient
import com.resonance.player.net.WrongCode
import com.resonance.player.net.correction
import com.resonance.player.net.expectedPositionMs
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.IOException

data class Following(val peerId: String, val name: String, val note: String)

/**
 * «Слушать вместе»: играем то же, что ведущее устройство, с того же места, и всё время подравниваемся.
 * Если слушатель сам поставил паузу или включил другое — перестаём повторять.
 */
class Follower(
    private val scope: CoroutineScope,
    private val player: ExoPlayer,
    private val onPlay: () -> Unit,
) {
    private val current = MutableStateFlow<Following?>(null)
    val following: StateFlow<Following?> = current

    /** Поправка на задержку динамиков (особенно Bluetooth): плюс — играть чуть раньше */
    @Volatile var offsetMs = 0

    private var job: Job? = null
    private var mediaId: String? = null
    private var wanted = false

    fun start(peerId: String, name: String, client: LanClient) {
        stop()
        current.value = Following(peerId, name, "Подключаюсь…")
        job = scope.launch {
            var failures = 0
            while (true) {
                try {
                    if (userTookOver()) return@launch finish()
                    val sent = SystemClock.elapsedRealtime()
                    val state = withContext(Dispatchers.IO) { client.state() }
                    val roundTrip = SystemClock.elapsedRealtime() - sent
                    failures = 0
                    if (userTookOver()) return@launch finish()
                    if (state.following) return@launch finish("$name сам повторяет за другим устройством")
                    var note = "Играем вместе"
                    if (!state.hasTrack || !state.stream) {
                        note = if (state.hasTrack) "Этот трек по сети не передаётся" else "Там сейчас тихо"
                        set(false)
                    } else {
                        val id = REMOTE_PREFIX + state.trackId
                        val expected = expectedPositionMs(state, roundTrip, offsetMs)
                        if (mediaId != id) {
                            mediaId = id
                            player.setMediaItem(
                                mediaItem(id, client.streamUrl(state.trackId), state.title, state.artist, client.artUrl(state.trackId)),
                                expected,
                            )
                            player.prepare()
                            set(state.playing)
                            if (state.playing) onPlay()
                        } else {
                            set(state.playing)
                            // пока догружается после перемотки, не дёргаем снова
                            if (player.playbackState == Player.STATE_READY) {
                                when (val c = correction(expected, player.currentPosition, state.playing)) {
                                    is Correction.Seek -> player.seekTo(c.toMs)
                                    is Correction.Speed -> speed(c.factor)
                                }
                            } else if (player.playbackState == Player.STATE_IDLE) {
                                throw IOException(player.playerError?.errorCodeName ?: "плеер остановился")
                            }
                        }
                    }
                    current.value = Following(peerId, name, note)
                } catch (e: WrongCode) {
                    return@launch finish(e.message)
                } catch (e: IOException) {
                    if (++failures >= 5) return@launch finish("Связь с $name потеряна")
                    mediaId = null
                    current.value = Following(peerId, name, "Нет связи, пробую ещё…")
                }
                delay(700)
            }
        }
    }

    private fun userTookOver(): Boolean {
        val id = mediaId ?: return false
        val item = player.currentMediaItem?.mediaId
        return item != id || (player.playbackState == Player.STATE_READY && player.playWhenReady != wanted)
    }

    private fun set(play: Boolean) {
        wanted = play
        player.playWhenReady = play
    }

    private fun speed(factor: Float) {
        if (player.playbackParameters.speed != factor) player.setPlaybackSpeed(factor)
    }

    var onFinished: (String?) -> Unit = {}

    private fun finish(message: String? = null) {
        stop()
        onFinished(message)
    }

    fun stop() {
        job?.cancel()
        job = null
        mediaId = null
        current.value = null
        speed(1f)
    }
}
