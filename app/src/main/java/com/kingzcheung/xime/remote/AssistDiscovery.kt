package com.kingzcheung.xime.remote

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import com.kingzcheung.xime.settings.ProfileVault
import com.kingzcheung.xime.settings.SettingsChannel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketTimeoutException

/** Only explicit, short-lived offers are discoverable. The receiver still confirms each request. */
internal class AssistDiscovery(private val context: Context) {
    data class Offer(val name: String, val address: InetAddress, val secret: ByteArray, val until: Long)

    private val networks = context.getSystemService(ConnectivityManager::class.java)
    private val discoveryKey = ProfileVault.syncKey(context, "assist-discovery-v1")
    private val model = when (Build.MODEL) {
        "PJD110" -> "一加 12"
        "24129PN74C" -> "小米 15"
        else -> Build.MODEL.take(40)
    }

    fun create(address: InetAddress) = JSONObject()
        .put("model", model)
        .put("address", address.hostAddress)
        .put("nonce", AssistLink.invitation())
        .put("until", System.currentTimeMillis() + 120_000)

    fun read(packet: JSONObject, remote: Boolean): Offer {
        val nonce = packet.getString("nonce")
        AssistLink.secret(nonce)
        val until = packet.getLong("until")
        require(until - System.currentTimeMillis() in 1..125_000L)
        val raw = packet.getString("address")
        val address = if (remote) AssistLink.peerAddress(raw) else {
            require(raw.matches(Regex("""[0-9]{1,3}(\.[0-9]{1,3}){3}""")))
            InetAddress.getByName(raw).also { require(it is Inet4Address && it.isSiteLocalAddress) }
        }
        return Offer(packet.getString("model").take(40), address,
            ProfileVault.syncKey(context, "assist-session-v1/$nonce"), until)
    }

    @Suppress("DEPRECATION")
    private fun network(remote: Boolean) = if (remote) networks.activeNetwork else networks.allNetworks.firstOrNull {
        networks.getNetworkCapabilities(it)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
    }

    fun address(remote: Boolean): InetAddress? {
        val net = network(remote) ?: return null
        return networks.getLinkProperties(net)?.linkAddresses?.map { it.address }?.firstOrNull {
            if (remote) runCatching {
                AssistLink.peerAddress(it.hostAddress.orEmpty())
            }.isSuccess else it is Inet4Address && it.isSiteLocalAddress
        }
    }

    suspend fun announce(packet: JSONObject, remote: Boolean) {
        if (remote) {
            SettingsChannel(context, assistance = true).put(FILE, packet)
            return
        }
        val net = requireNotNull(network(false))
        val data = ProfileVault.seal(packet.toString().encodeToByteArray(), discoveryKey)
        val broadcast = InetAddress.getByName("255.255.255.255")
        DatagramSocket().use { socket ->
            net.bindSocket(socket)
            socket.broadcast = true
            while (currentCoroutineContext().isActive) {
                socket.send(DatagramPacket(data, data.size, broadcast, PORT))
                delay(900)
            }
        }
    }

    suspend fun find(remote: Boolean, onOffer: suspend (Offer) -> Unit) {
        val local = requireNotNull(address(remote))
        if (remote) {
            val channel = SettingsChannel(context, assistance = true)
            repeat(6) {
                if (FILE in channel.list()) {
                    val packet = channel.get(FILE)
                    if (packet.optLong("until") > System.currentTimeMillis()) {
                        val offer = read(packet, true)
                        if (offer.address != local) {
                            onOffer(offer)
                            return
                        }
                    }
                }
                delay(4000)
            }
            return
        }
        val net = requireNotNull(network(false))
        val seen = mutableSetOf<InetAddress>()
        DatagramSocket(null).use { socket ->
            socket.reuseAddress = true
            socket.bind(InetSocketAddress(PORT))
            net.bindSocket(socket)
            socket.soTimeout = 500
            val end = android.os.SystemClock.elapsedRealtime() + 20_000
            while (currentCoroutineContext().isActive && android.os.SystemClock.elapsedRealtime() < end) {
                val packet = DatagramPacket(ByteArray(2048), 2048)
                try { socket.receive(packet) } catch (_: SocketTimeoutException) { continue }
                if (packet.address == local || packet.address in seen || !packet.address.isSiteLocalAddress) continue
                val offer = runCatching {
                    val plain = ProfileVault.open(packet.data.copyOf(packet.length), discoveryKey)
                    read(JSONObject(plain.decodeToString()), false)
                }.getOrNull() ?: continue
                if (offer.address == packet.address && seen.add(offer.address)) onOffer(offer)
            }
        }
    }

    companion object {
        private const val PORT = 38474
        private const val FILE = "offer.bin"
    }
}
