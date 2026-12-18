package com.resonance.player.net

import kotlin.math.abs

/** Как подогнать своё воспроизведение под ведущее устройство */
sealed interface Correction {
    data class Seek(val toMs: Long) : Correction
    data class Speed(val factor: Float) : Correction
}

/**
 * Где сейчас ведущий: позиция из ответа плюс половина времени запроса (пока ответ шёл,
 * музыка там играла дальше) и ручная поправка на задержку динамиков.
 */
fun expectedPositionMs(state: DeviceState, roundTripMs: Long, offsetMs: Int): Long {
    val position = (state.position * 1000).toLong()
    val travelled = if (state.playing) roundTripMs / 2 + offsetMs else 0
    return (position + travelled).coerceAtLeast(0)
}

/** Большое расхождение — перемотка, малое — незаметно ускоряемся или замедляемся */
fun correction(expectedMs: Long, actualMs: Long, playing: Boolean): Correction {
    val drift = expectedMs - actualMs
    return when {
        !playing -> if (abs(drift) > 200) Correction.Seek(expectedMs) else Correction.Speed(1f)
        // с запасом вперёд: сама перемотка занимает время
        abs(drift) > 900 -> Correction.Seek(expectedMs + 200)
        drift > 250 -> Correction.Speed(1.06f)
        drift < -250 -> Correction.Speed(0.94f)
        drift > 40 -> Correction.Speed(1.015f)
        drift < -40 -> Correction.Speed(0.985f)
        else -> Correction.Speed(1f)
    }
}
