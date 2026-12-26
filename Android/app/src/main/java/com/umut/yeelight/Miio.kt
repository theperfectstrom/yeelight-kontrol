package com.umut.yeelight

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.random.Random

open class MiioException(message: String) : IOException(message)
class RejectedException(message: String) : MiioException(message)

private const val PORT = 54321

private fun md5(vararg parts: ByteArray): ByteArray =
    MessageDigest.getInstance("MD5").run { parts.forEach(::update); digest() }

internal fun helloPacket(): ByteArray = ByteArray(32) { 0xFF.toByte() }.apply {
    this[0] = 0x21; this[1] = 0x31; this[2] = 0; this[3] = 32
}

internal fun validHeader(p: ByteArray, len: Int): Boolean =
    len >= 32 && p[0] == 0x21.toByte() && p[1] == 0x31.toByte() &&
        (((p[2].toInt() and 0xFF) shl 8) or (p[3].toInt() and 0xFF)) == len

/** Wi-Fi ağı; yalnızca taranacak alt ağı bulmak için. (Sokete bindSocket ile bağlamak LineageOS 11de yanıtları kaybettiriyor.) */
internal fun wifiNetwork(context: Context): Network? {
    val cm = context.getSystemService(ConnectivityManager::class.java) ?: return null
    return cm.allNetworks.firstOrNull { n ->
        cm.getNetworkCapabilities(n)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
    }
}

internal fun openSocket(network: Network?, timeoutMs: Int): DatagramSocket =
    DatagramSocket().apply {
        soTimeout = timeoutMs
    }

/** Tek bir miIO cihazına şifreli komut gönderir (Windows panelindeki Bulb.Send ile aynı protokol). */
class MiioDevice(val address: InetAddress, private val token: ByteArray, private val network: Network?) {
    private val key = md5(token)
    private val iv = md5(key, token)
    private var nextId = Random.nextInt(1000, 50000)

    @Synchronized
    fun send(method: String, params: JSONArray = JSONArray(), timeoutMs: Int = 2000): Any? {
        var last: IOException? = null
        repeat(2) {
            try { return sendOnce(method, params, timeoutMs) }
            catch (e: SocketTimeoutException) { last = MiioException("Ampul yanıt vermedi.") }
        }
        throw last!!
    }

    private fun sendOnce(method: String, params: JSONArray, timeoutMs: Int): Any? = openSocket(network, timeoutMs).use { socket ->
        fun receive(p: DatagramPacket, stage: String) {
            while (true) {
                try { socket.receive(p) } catch (e: SocketTimeoutException) { android.util.Log.w("Yeelight", "$stage timeout $address"); throw e }
                if (p.address == address && p.port == PORT) return
            }
        }
        val hello = helloPacket()
        socket.send(DatagramPacket(hello, hello.size, address, PORT))
        val buffer = ByteArray(4096)
        val handshake = DatagramPacket(buffer, buffer.size)
        receive(handshake, "hello")
        if (handshake.length != 32 || !validHeader(buffer, 32)) throw MiioException("Geçersiz miIO el sıkışması.")
        val deviceId = buffer.copyOfRange(8, 12)
        val stamp = ((buffer[12].toInt() and 0xFF) shl 24) or ((buffer[13].toInt() and 0xFF) shl 16) or
            ((buffer[14].toInt() and 0xFF) shl 8) or (buffer[15].toInt() and 0xFF)

        val id = ++nextId
        val clear = JSONObject().put("id", id).put("method", method).put("params", params).toString().toByteArray()
        val cipher = aes(Cipher.ENCRYPT_MODE, clear)
        val total = 32 + cipher.size
        val header = ByteArray(16).apply {
            this[0] = 0x21; this[1] = 0x31
            this[2] = (total shr 8).toByte(); this[3] = total.toByte()
            deviceId.copyInto(this, 8)
            val s = stamp + 1
            this[12] = (s shr 24).toByte(); this[13] = (s shr 16).toByte(); this[14] = (s shr 8).toByte(); this[15] = s.toByte()
        }
        val packet = header + md5(header, token, cipher) + cipher
        socket.send(DatagramPacket(packet, packet.size, address, PORT))

        // Gecikmiş eski yanıtları atla, bizim id'yi bekle.
        repeat(4) {
            val reply = DatagramPacket(buffer, buffer.size)
            receive(reply, "cmd")
            val len = reply.length
            if (!validHeader(buffer, len) || len <= 32) return@repeat
            val body = buffer.copyOfRange(32, len)
            if (!md5(buffer.copyOfRange(0, 16), token, body).contentEquals(buffer.copyOfRange(16, 32)))
                throw MiioException("Token doğrulanamadı.")
            val text = String(aes(Cipher.DECRYPT_MODE, body)).trimEnd('\u0000')
            val payload = JSONObject(text)
            if (payload.optInt("id") != id) return@repeat
            payload.optJSONObject("error")?.let { throw RejectedException("Ampul reddetti: " + it.optString("message", it.toString())) }
            if (!payload.has("result")) throw MiioException("Komut sonucu eksik.")
            return payload.get("result")
        }
        throw MiioException("Komut yanıtı gelmedi.")
    }

    private fun aes(mode: Int, data: ByteArray): ByteArray =
        Cipher.getInstance("AES/CBC/PKCS5Padding").also {
            it.init(mode, SecretKeySpec(key, "AES"), IvParameterSpec(this.iv))
        }.doFinal(data)
}

/** Wi-Fi alt ağında 54321'e hello atıp yanıt veren miIO cihazlarını toplar. */
object Discovery {
    fun responders(context: Context, network: Network?, waitMs: Long = 2500): List<InetAddress> {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val link = network?.let { cm?.getLinkProperties(it) }
        val local = link?.linkAddresses?.firstOrNull { it.address is Inet4Address }
        val targets = mutableListOf<InetAddress>(InetAddress.getByName("255.255.255.255"))
        if (local != null) {
            val ip = local.address.address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 0xFF) }
            val prefix = local.prefixLength.coerceIn(24, 30) // büyük ağlarda kendi /24'ümüzü tara
            val mask = -1 shl (32 - prefix)
            val first = ip and mask
            val last = first or mask.inv()
            targets += toAddress(last)
            for (host in (first + 1) until last) if (host != ip) targets += toAddress(host)
        }

        val found = java.util.Collections.synchronizedSet(LinkedHashSet<InetAddress>())
        openSocket(network, 200).use { socket ->
            socket.broadcast = true
            val hello = helloPacket()
            val deadline = System.currentTimeMillis() + waitMs
            // Yanıtları gönderim sürerken topla; tarama 3 tur ve aralıklı (paket kaybına karşı).
            val reader = Thread {
                val buffer = ByteArray(64)
                while (System.currentTimeMillis() < deadline) {
                    val reply = DatagramPacket(buffer, buffer.size)
                    try { socket.receive(reply) } catch (_: IOException) { continue }
                    if (reply.port == PORT && reply.length == 32 && validHeader(buffer, 32)) found += reply.address
                }
            }.apply { start() }
            repeat(3) { round ->
                targets.forEachIndexed { i, target ->
                    if (target in found) return@forEachIndexed
                    try { socket.send(DatagramPacket(hello, hello.size, target, PORT)) } catch (_: IOException) { }
                    if (i % 16 == 15) Thread.sleep(4)
                }
                if (round < 2) Thread.sleep(400)
            }
            reader.join()
        }
        return synchronized(found) { found.toList() }
    }

    private fun toAddress(v: Int): InetAddress =
        InetAddress.getByAddress(byteArrayOf((v shr 24).toByte(), (v shr 16).toByte(), (v shr 8).toByte(), v.toByte()))
}
