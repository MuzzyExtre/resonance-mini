package com.resonance.player

import com.resonance.player.data.Song
import com.resonance.player.data.Store
import com.resonance.player.lyrics.parseLrc
import com.resonance.player.ui.count
import com.resonance.player.ym.Phase
import com.resonance.player.ym.Station
import com.resonance.player.ym.StationMusic
import com.resonance.player.ym.StationState
import com.resonance.player.ym.Yandex
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PortTest {
    @get:Rule val folder = TemporaryFolder()

    @Test fun lrcWithOffsetAndSeveralStamps() {
        val l = parseLrc("[ar:Кто-то]\n[offset:+500]\n[00:10.50][01:00.00]Припев\n[00:05.00]Начало")
        assertEquals(listOf(4.5, 10.0, 59.5), l.lines.map { it.at })
        assertEquals("Начало", l.lines[l.lineAt(6.0)].text)
        assertEquals(-1, l.lineAt(1.0))
        assertEquals("просто текст", parseLrc("просто текст").plain)
    }

    @Test fun uploadsAndAvailability() {
        val track = JSONObject("""{"id":"01234567-abcd-4567-89ab-0123456789ab","title":"Next Semester","ugcArtistName":"Twenty One Pilots","available":true}""")
        assertEquals(true, Yandex.available(track))
        assertEquals("Twenty One Pilots", Yandex.song(track).artist)
        assertEquals(false, Yandex.available(track.put("available", false)))
        assertEquals(false, Yandex.trackId("../invalid"))
    }

    @Test fun gainFromTags() {
        assertEquals(0.501187, com.resonance.player.player.replayGain("replaygain_track_gain", "-6.00 dB")!!, 0.00001)
        assertNull(com.resonance.player.player.replayGain("title", "6 dB"))
    }

    @Test fun fiveBandsAndBypass() {
        val dsp = com.resonance.player.player.PcmSound(48000, 2)
        fun energy(bands: List<Int>): Double {
            val input = java.nio.ByteBuffer.allocate(48000 * 4)
            repeat(48000) { input.putShort((10000 * kotlin.math.sin(it * 2 * Math.PI * 910 / 48000)).toInt().toShort()); input.putShort(0) }
            val output = java.nio.ByteBuffer.allocate(input.capacity())
            input.flip()
            dsp.process(input, output, com.resonance.player.player.Sound(bands))
            if (bands.all { it == 0 }) org.junit.Assert.assertArrayEquals(input.array(), output.array())
            output.flip()
            var total = 0.0
            repeat(48000) { val x = output.short.toDouble(); total += x*x; assertEquals(0, output.short.toInt()) }
            return total
        }
        val baseline = energy(List(5) { 0 })
        org.junit.Assert.assertTrue(energy(listOf(0,0,-12,0,0)) < baseline / 8)
    }

    @Test fun yandexTrackFromJson() {
        val song = Yandex.song(
            JSONObject("""{"id":"42","title":"Песня","version":"Remix","durationMs":61000,"coverUri":"avatars.yandex.net/a/%%",
                "artists":[{"name":"А"},{"name":"Б"}],"albums":[{"id":7,"title":"Альбом"}]}""")
        )
        assertEquals("ym-42", song.key)
        assertEquals("Песня (Remix)", song.title)
        assertEquals("А, Б", song.artist)
        assertEquals("7", song.albumId)
        assertEquals("https://avatars.yandex.net/a/200x200", song.coverUrl(200))
    }

    @Test fun directUrlIsSignedAndOnlyForYandex() {
        val xml = "<host>s1.storage.yandex.net</host><path>/a/b.mp3</path><ts>123</ts><s>salt</s>"
        val url = Yandex.directUrl(xml)!!
        assertEquals(true, url.matches(Regex("https://s1\\.storage\\.yandex\\.net/get-mp3/[0-9a-f]{32}/123/a/b\\.mp3")))
        assertNull(Yandex.directUrl(xml.replace("s1.storage.yandex.net", "evil.example.com")))
    }

    @Test fun stationStateFromMessage() {
        val s = StationState(Phase.CONNECTED, "Кухня").updated(
            """{"state":{"playing":true,"volume":0.4,"playerState":{"id":"42","title":"Песня","subtitle":"Кто-то",
                "duration":100,"progress":10,"extra":{"coverURI":"avatars.yandex.net/a/%%"}}}}""", 1000,
        )!!
        assertEquals("Станция «Кухня»", s.label)
        assertEquals("42", s.trackId)
        assertEquals(true, s.connected && s.hasTrack && s.playing)
        assertEquals(12.0, s.position(3000), 0.001)
        assertEquals(100.0, s.position(1_000_000), 0.001)
        assertEquals(false, s.updated("""{"state":{"playing":false}}""", 0)!!.hasTrack)
        assertNull(s.updated("""{"status":"SUCCESS"}""", 0))
        assertNull(s.updated("", 0))
    }

    @Test fun yandexLinks() {
        assertEquals(StationMusic("track", "5"), Station.parseLink("Вот https://music.yandex.ru/album/7/track/5?utm=1"))
        assertEquals(StationMusic("album", "7"), Station.parseLink("https://music.yandex.ru/album/7"))
        assertNull(Station.parseLink("https://example.com/album/7"))
    }

    @Test fun russianPlurals() {
        assertEquals(listOf("1 трек", "2 трека", "5 треков", "11 треков", "591 трек"), listOf(1, 2, 5, 11, 591).map(::count))
    }

    @Test fun playlistsAndResumeSurviveRestart() {
        val dir = folder.newFolder()
        val song = Song("1", "Т", "А", uri = "content://x/1")
        Store(dir).apply {
            createPlaylist("Дорога")
            addTo("Дорога", song)
            addTo("Дорога", song)
        }
        val again = Store(dir)
        assertEquals(listOf(song), again.playlists.value.single().songs)
        again.saveResume(com.resonance.player.data.Resume(listOf(song), 0, 5000))
        assertEquals(5000L, Store(dir).resume()!!.positionMs)
    }
}
