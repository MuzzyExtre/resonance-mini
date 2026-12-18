package com.resonance.player.net

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import kotlin.concurrent.thread

data class Peer(val id: String, val name: String, val kind: String, val host: String, val port: Int, val seen: Long)

/** Ищет устройства по UDP-маякам и, если задан [announce], объявляет о себе */
class Discovery(private val selfId: String) {
    private val found = MutableStateFlow<List<Peer>>(emptyList())
    val peers: StateFlow<List<Peer>> = found

    @Volatile var announce: Beacon? = null
    @Volatile private var socket: DatagramSocket? = null

    @Synchronized
    fun start() {
        if (socket != null) return
        val s = runCatching {
            DatagramSocket(null).apply {
                reuseAddress = true
                broadcast = true
                bind(InetSocketAddress(BEACON_PORT))
            }
        }.getOrNull() ?: return
        socket = s
        thread(name = "resonance-listen", isDaemon = true) {
            val buffer = ByteArray(1024)
            while (!s.isClosed) {
                val packet = DatagramPacket(buffer, buffer.size)
                if (runCatching { s.receive(packet) }.isFailure) break
                val from = packet.address
                if (!from.isLocalNetwork()) continue
                val beacon = Beacon.parse(String(packet.data, 0, packet.length, Charsets.UTF_8)) ?: continue
                if (beacon.id == selfId) continue
                val peer = Peer(beacon.id, beacon.name, beacon.kind, from.hostAddress ?: continue, beacon.port, System.currentTimeMillis())
                synchronized(this) {
                    found.value = (found.value.filter { it.id != peer.id } + peer).sortedBy { it.name }.takeLast(32)
                }
            }
        }
        thread(name = "resonance-announce", isDaemon = true) {
            while (!s.isClosed) {
                announce?.let { send(s, it) }
                synchronized(this) {
                    val alive = System.currentTimeMillis() - 7000
                    found.value = found.value.filter { it.seen > alive }
                }
                runCatching { Thread.sleep(2000) }
            }
        }
    }

    @Synchronized
    fun stop() {
        socket?.close()
        socket = null
        found.value = emptyList()
    }

    private fun send(s: DatagramSocket, beacon: Beacon) {
        val data = beacon.json().toByteArray(Charsets.UTF_8)
        val targets = mutableSetOf<InetAddress>(InetAddress.getByName("255.255.255.255"))
        runCatching {
            NetworkInterface.getNetworkInterfaces().toList()
                .filter { it.isUp && !it.isLoopback }
                .flatMap { it.interfaceAddresses }
                .mapNotNullTo(targets) { it.broadcast }
        }
        targets.forEach { runCatching { s.send(DatagramPacket(data, data.size, it, BEACON_PORT)) } }
    }
}
