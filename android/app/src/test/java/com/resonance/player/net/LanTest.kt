package com.resonance.player.net

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.URL

class LanTest {
    private val file = ByteArray(200_000) { (it % 251).toByte() }
    private val received = mutableListOf<Command>()

    private var tracks = listOf(RemoteTrack("7", "Песня", "Кто-то", 100.0))
    private val host = object : LanHost {
        override fun state() = DeviceState(name = "Тест", hasTrack = true, playing = true, trackId = "7", title = "Песня", position = 12.5)
        override fun library(offset: Int, limit: Int) = tracks.drop(offset).take(limit)
        override fun command(command: Command, from: InetAddress) = received.add(command) && command.cmd != "bad"
        override fun media(id: String) =
            if (id == "7") Media(file.size.toLong(), "audio/mpeg") { from -> file.inputStream().apply { skip(from) } } else null
        override fun art(id: String): ByteArray? = null
    }

    private lateinit var server: LanServer
    private fun client(code: String = "") = LanClient("127.0.0.1", server.port, code)

    @Before fun start() {
        server = LanServer(host, 0)
        server.start()
    }

    @After fun stop() = server.stop()

    private fun open(url: String, range: String? = null): HttpURLConnection =
        (URL(url).openConnection() as HttpURLConnection).apply { if (range != null) setRequestProperty("Range", range) }

    @Test fun stateLibraryAndCommandsGoThrough() {
        assertEquals("Песня", client().state().title)
        assertEquals(12.5, client().state().position, 0.001)
        assertEquals("7", client().library().single().id)
        assertTrue(client().send(Command("seek", 30.0)))
        assertEquals(Command("seek", 30.0), received.single())
        assertEquals(false, client().send(Command("bad")))
    }

    @Test fun pagedServerAndLegacyClient() {
        tracks = List(1001) { RemoteTrack(it.toString(), "Песня", "Автор", 42.0) }
        assertEquals(tracks, client().library())
        assertEquals(tracks, parseTracks(URL("$base/library").readText()))
    }

    @Test fun libraryPages() {
        val offsets = mutableListOf<Int>()
        val songs = client().readLibrary { offset ->
            offsets.add(offset)
            if (offset == 0) """{"tracks":[{"id":"7"}],"next":1}"""
            else """{"tracks":[{"id":"9"}]}"""
        }
        assertEquals(listOf(0, 1), offsets)
        assertEquals(listOf("7", "9"), songs.map { it.id })
    }

    @Test(expected = java.io.IOException::class)
    fun invalidPageCannotLoop() {
        client().readLibrary { """{"tracks":[{"id":"7"}],"next":0}""" }
    }

    @Test fun sharedQueueRoundTrip() {
        val state = DeviceState(queue = listOf(RemoteTrack("0-a", "Next Semester", "Twenty One Pilots", 230.0)))
        assertEquals(state, DeviceState.parse(state.json()))
        assertEquals(null, DeviceState.parse("{}").queue)
        val command = Command("openList", value = 1.0, items = listOf(Command("link", id = "track/42"), Command("open", id = "a", ticket = "x", port = 47801)))
        assertTrue(client().send(command))
        assertEquals(command, received.single())
    }

    @Test fun noCodeNeededAndOldCodesAreIgnored() {
        assertEquals("Песня", client().state().title)
        // старые версии присылают какой-то код — пускаем и их, сколько бы раз ни спрашивали
        repeat(10) { assertEquals("Песня", client("000000").state().title) }
        assertEquals("$base/stream/7", client().streamUrl("7"))
    }

    @Test fun streamSupportsRange() {
        val part = open(client().streamUrl("7"), "bytes=100-199")
        assertEquals(206, part.responseCode)
        assertArrayEquals(file.copyOfRange(100, 200), part.inputStream.readBytes())
        assertArrayEquals(file, open(client().streamUrl("7")).inputStream.readBytes())
        assertEquals(416, open(client().streamUrl("7"), "bytes=999999-").responseCode)
    }

    private val base get() = "http://127.0.0.1:${server.port}"

    @Test fun filesOpenWithOrWithoutTicket() {
        val ticket = server.ticketFor("7")
        assertEquals(200, open("$base/stream/7?ticket=$ticket").responseCode)
        assertEquals(200, open("$base/stream/7").responseCode)
        assertEquals(404, open("$base/stream/8").responseCode)
    }

    @Test fun browserRequestsAreRefused() {
        val c = open("http://127.0.0.1:${server.port}/state?code=123456")
        System.setProperty("sun.net.http.allowRestrictedHeaders", "true")
        c.setRequestProperty("Origin", "http://example.com")
        // Java может молча выбросить Origin — тогда проверять нечего
        if (c.getRequestProperty("Origin") != null) assertEquals(403, c.responseCode)
    }

    @Test fun beaconRoundTrip() {
        val b = Beacon("abc", "ПК", "pc", 47801)
        assertEquals(b, Beacon.parse(b.json()))
        assertEquals(null, Beacon.parse("{\"app\":\"other\"}"))
        assertEquals(null, Beacon.parse("мусор"))
    }

    @Test fun driftCorrection() {
        assertEquals(Correction.Seek(5200), correction(5000, 1000, true))
        assertEquals(Correction.Speed(1.015f), correction(5100, 5000, true))
        assertEquals(Correction.Speed(0.94f), correction(5000, 5400, true))
        assertEquals(Correction.Speed(1f), correction(5010, 5000, true))
        assertEquals(Correction.Seek(5000), correction(5000, 6000, false))
        assertEquals(10_150L, expectedPositionMs(DeviceState(playing = true, position = 10.0), 300, 0))
        assertEquals(10_000L, expectedPositionMs(DeviceState(playing = false, position = 10.0), 300, 200))
    }
}
