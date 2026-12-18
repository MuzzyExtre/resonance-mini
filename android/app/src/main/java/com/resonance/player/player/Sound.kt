package com.resonance.player.player

import android.content.Context
import androidx.media3.common.C
import androidx.media3.common.Player
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.audio.DefaultAudioSink
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import java.nio.ByteBuffer
import kotlin.math.*

data class Sound(val bands: List<Int> = List(5) { 0 }, val level: Boolean = false, val fade: Int = 0)

class SoundSettings(context: Context) {
    private val prefs = context.getSharedPreferences("audio", Context.MODE_PRIVATE)
    val state = MutableStateFlow(Sound(List(5) { prefs.getInt("band$it", 0).coerceIn(-12, 12) },
        prefs.getBoolean("level", false), prefs.getInt("fade", 0).coerceIn(0, 12)))

    fun change(sound: Sound) {
        state.value = sound
        prefs.edit().apply {
            sound.bands.forEachIndexed { index, gain -> putInt("band$index", gain) }
            putBoolean("level", sound.level)
            putInt("fade", sound.fade)
        }.apply()
    }
}

// Биквадратный фильтр с отдельной памятью для каждого канала.
private class Peak(rate: Int, hz: Int, db: Int) {
    private val a = 10.0.pow(db / 40.0)
    private val omega = 2 * PI * hz / rate
    private val alpha = sin(omega) / 1.7
    private val norm = 1 + alpha / a
    private val b0 = (1 + alpha * a) / norm
    private val b1 = -2 * cos(omega) / norm
    private val b2 = (1 - alpha * a) / norm
    private val a2 = (1 - alpha / a) / norm
    private var z1 = 0.0
    private var z2 = 0.0

    fun sample(x: Double): Double {
        val y = x * b0 + z1
        z1 = (x - y) * b1 + z2
        z2 = x * b2 - y * a2
        return y
    }
}

internal class PcmSound(private val rate: Int, private val channels: Int) {
    private var previous: List<Int>? = null
    private var filters = emptyArray<Array<Peak>>()
    private var gain = 1.0
    private var trim = 1.0

    fun process(input: ByteBuffer, output: ByteBuffer, sound: Sound, replay: Double? = null) {
        if (previous != sound.bands) {
            val hz = intArrayOf(60, 230, 910, 3600, 12000)
            filters = Array(channels) {
                hz.indices.filter { sound.bands[it] != 0 && hz[it] < rate / 2 }
                    .map { Peak(rate, hz[it], sound.bands[it]) }.toTypedArray()
            }
            trim = 10.0.pow(-max(0, sound.bands.max()) / 20.0)
            previous = sound.bands
        }
        if (!sound.level && filters.first().isEmpty()) {
            output.put(input)
            return
        }
        val count = input.remaining() / 2
        if (sound.level && replay != null) gain = replay
        else if (sound.level && count > 0) {
            var sum = 0.0
            for (i in 0 until count) {
                val x = input.getShort(input.position() + i * 2) / 32768.0
                sum += x * x
            }
            val rms = sqrt(sum / count)
            if (rms > 0.003) {
                val target = (0.15 / rms).coerceIn(0.35, 1.8)
                val seconds = if (target < gain) 0.15 else 2.0
                gain += (target - gain) * (1 - exp(-count / (seconds * channels * rate)))
            }
        } else gain = 1.0
        for (i in 0 until count) {
            var x = input.short / 32768.0
            for (filter in filters[i % channels]) x = filter.sample(x)
            x *= trim * gain
            if (abs(x) > 0.92) x = sign(x) * (0.92 + 0.079 * tanh((abs(x) - 0.92) / 0.079))
            output.putShort((x * 32768).roundToInt().toShort())
        }
    }
}

internal fun replayGain(key: String?, value: String?): Double? {
    if (!key.equals("REPLAYGAIN_TRACK_GAIN", true)) return null
    val db = Regex("""([-+]?\d{1,2}(?:\.\d{1,6})?)\s*dB""", RegexOption.IGNORE_CASE)
        .matchEntire(value?.trim().orEmpty())?.groupValues?.get(1)?.toDoubleOrNull() ?: return null
    return 10.0.pow(db.coerceIn(-30.0, 12.0) / 20)
}

private class ToneProcessor(val settings: SoundSettings) : BaseAudioProcessor() {
    @Volatile var replay: Double? = null
    private var dsp: PcmSound? = null
    override fun onConfigure(input: AudioProcessor.AudioFormat): AudioProcessor.AudioFormat =
        if (input.encoding == C.ENCODING_PCM_16BIT) input else AudioProcessor.AudioFormat.NOT_SET
    override fun onFlush() {
        dsp = PcmSound(inputAudioFormat.sampleRate, inputAudioFormat.channelCount)
    }
    override fun queueInput(input: ByteBuffer) {
        val output = replaceOutputBuffer(input.remaining())
        dsp!!.process(input, output, settings.state.value, replay)
        output.flip()
    }
}

internal class SoundRenderers(context: Context, private val sound: SoundSettings) : DefaultRenderersFactory(context) {
    private val processor = ToneProcessor(sound)
    fun attach(player: ExoPlayer) {
        player.addListener(object : Player.Listener {
            override fun onTracksChanged(tracks: androidx.media3.common.Tracks) {
                processor.replay = null
                for (group in tracks.groups) {
                    if (group.type != C.TRACK_TYPE_AUDIO || !group.isSelected) continue
                    for (n in 0 until group.length) {
                        val metadata = group.getTrackFormat(n).metadata ?: continue
                        for (i in 0 until metadata.length()) {
                            val gain = when (val tag = metadata[i]) {
                                is androidx.media3.extractor.metadata.id3.TextInformationFrame ->
                                    replayGain(tag.description, tag.values.firstOrNull())
                                is androidx.media3.extractor.metadata.flac.VorbisComment ->
                                    replayGain(tag.key, tag.value)
                                else -> null
                            }
                            if (gain != null) { processor.replay = gain; return }
                        }
                    }
                }
            }
        })
    }

    override fun buildAudioSink(context: Context, enableFloatOutput: Boolean, enableAudioTrackPlaybackParams: Boolean) =
        DefaultAudioSink.Builder(context).setAudioProcessors(arrayOf(processor)).build()
}

// Вспомогательный декодер играет начало следующего трека. Основная сессия сохраняет очередь и управление.
internal class Overlap(
    scope: CoroutineScope, val player: ExoPlayer, val settings: SoundSettings,
    val blocked: () -> Boolean, val create: () -> ExoPlayer,
) : Player.Listener {
    private var head: ExoPlayer? = null
    private var target = C.INDEX_UNSET
    private var failed = false
    private var mixed = false
    private var original = 1f
    private var handoff = false
    private var handoffAt = 0L

    init {
        player.addListener(this)
        scope.launch {
            try {
                while (true) {
                    delay(if (head == null) 250 else 35)
                    if (handoff && (head?.isPlaying != true || !player.playWhenReady ||
                        android.os.SystemClock.elapsedRealtime() - handoffAt > 1500)) clear()
                    if (settings.state.value.fade > 0 && player.isPlaying && !blocked()) tick()
                    else if (head != null && !handoff) clear()
                }
            } finally { clear() }
        }
    }

    fun route(device: android.media.AudioDeviceInfo?) { head?.setPreferredAudioDevice(device) }

    private fun clear() {
        val previous = head
        head = null
        target = C.INDEX_UNSET
        if (mixed) player.volume = original
        mixed = false
        handoff = false
        previous?.release()
    }

    override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
        if (!playWhenReady) clear()
    }

    override fun onMediaItemTransition(item: androidx.media3.common.MediaItem?, reason: Int) {
        failed = false
        val next = head ?: return
        if (reason == Player.MEDIA_ITEM_TRANSITION_REASON_AUTO && mixed && next.isPlaying &&
            player.currentMediaItemIndex == target && player.playWhenReady && !blocked()) {
            handoff = true
            handoffAt = android.os.SystemClock.elapsedRealtime()
            player.volume = 0f
            player.seekTo(next.currentPosition)
        } else clear()
    }

    override fun onEvents(player: Player, events: Player.Events) {
        if (handoff && (player.isPlaying || player.playerError != null || !player.playWhenReady)) clear()
    }

    private fun tick() {
        if (handoff) { clear(); return }
        val index = player.nextMediaItemIndex
        val left = player.duration - player.currentPosition
        val length = min(settings.state.value.fade * 1000L, player.duration / 2)
        if (index == C.INDEX_UNSET || player.repeatMode == Player.REPEAT_MODE_ONE ||
            left !in 1..(length + 4000) || length <= 0 || failed) {
            if (head != null) clear()
            return
        }
        val item = player.getMediaItemAt(index)
        if (index != target || head?.currentMediaItem != item) {
            clear()
            target = index
            head = create().apply {
                volume = 0f
                setMediaItem(item)
                prepare()
            }
        }
        val next = head ?: return
        if (next.playerError != null) { failed = true; clear(); return }
        if (next.playbackState != Player.STATE_READY || next.duration <= 0) {
            if (mixed) clear()
            return
        }
        val fade = min(length, next.duration / 2)
        if (left > fade) { if (mixed) clear(); return }
        if (!mixed) {
            original = player.volume
            mixed = true
            next.play()
        }
        val angle = (1.0 - left.toDouble() / fade) * PI / 2
        player.volume = original * cos(angle).toFloat()
        next.volume = original * sin(angle).toFloat()
    }
}
