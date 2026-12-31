package com.umut.yeelight

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.InetAddress
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Token (Android Keystore ile şifreli) ve son bilinen IP. */
object Store {
    private const val ALIAS = "yeelight_token"
    private fun prefs(c: Context) = c.getSharedPreferences("yeelight", Context.MODE_PRIVATE)

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
            init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build())
            generateKey()
        }
    }

    fun token(c: Context): ByteArray? = try {
        prefs(c).getString("token", null)?.let {
            val raw = Base64.decode(it, Base64.NO_WRAP)
            Cipher.getInstance("AES/GCM/NoPadding").run {
                init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, raw, 0, 12))
                doFinal(raw, 12, raw.size - 12)
            }
        }
    } catch (_: Exception) { null }

    fun saveToken(c: Context, token: ByteArray) {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, key()) }
        val raw = cipher.iv + cipher.doFinal(token)
        prefs(c).edit().putString("token", Base64.encodeToString(raw, Base64.NO_WRAP)).apply()
    }

    fun ip(c: Context): String? = prefs(c).getString("ip", null)
    fun saveIp(c: Context, ip: String?) = prefs(c).edit().putString("ip", ip).apply()
    fun manualIp(c: Context): String? = prefs(c).getString("manual_ip", null)
    fun saveManualIp(c: Context, ip: String?) = prefs(c).edit().putString("manual_ip", ip).apply()
}

data class BulbState(
    val power: Boolean = false,
    val bright: Int = 50,
    val ct: Int = 4000,
    val rgb: Int = 0xFFFFFF,
    val mode: Int = 2, // 1 renk, 2 beyaz (ct), 3 hsv
    val hue: Int = 0,
    val sat: Int = 100,
    val delayOff: Int = 0,
)

class NeedTokenException : Exception("Token gerekli.")

/** Bağlanma aşaması; kullanıcı son IP denemesini tarama sanmasın diye ayrı gösterilir. */
sealed interface ConnectPhase {
    data class TryingIp(val ip: String) : ConnectPhase
    data object Scanning : ConnectPhase
}

fun connectingText(phase: ConnectPhase?): String = when (phase) {
    is ConnectPhase.TryingIp -> "Son IP deneniyor (${phase.ip})…"
    ConnectPhase.Scanning -> "Ağ taranıyor…"
    null -> "Bağlanıyor…"
}

private const val KNOWN_IP_ROUNDS = 2
private const val KNOWN_IP_RETRY_DELAY_MS = 700L

/** Bilinen adresleri sırayla dener; Wi-Fi yeni uyanıyor olabileceği için kısa bir aradan sonra turu yineler. */
internal suspend fun <T : Any> firstAnswering(
    addresses: List<String>,
    rounds: Int = KNOWN_IP_ROUNDS,
    retryDelayMs: Long = KNOWN_IP_RETRY_DELAY_MS,
    attempt: suspend (String) -> T?,
): T? {
    if (addresses.isEmpty()) return null
    repeat(rounds) { round ->
        if (round > 0) delay(retryDelayMs)
        for (address in addresses) attempt(address)?.let { return it }
    }
    return null
}

/** Uygulama ve hızlı ayar kutucuğunun paylaştığı tek ampul bağlantısı. */
object Bulb {
    private val lock = Mutex()
    private var device: MiioDevice? = null
    var model: String? = null
        private set

    val address: String? get() = device?.address?.hostAddress

    private val _phase = MutableStateFlow<ConnectPhase?>(null)
    val phase: StateFlow<ConnectPhase?> = _phase

    fun forget() { device = null; model = null }

    suspend fun call(context: Context, method: String, vararg params: Any): Any? = withContext(Dispatchers.IO) {
        val args = JSONArray().apply { params.forEach { put(it) } }
        val dev = lock.withLock { device ?: connect(context.applicationContext) }
        try { dev.send(method, args) }
        catch (e: RejectedException) { throw e }
        catch (e: java.io.IOException) {
            // IP değişmiş olabilir: yeniden bul ve bir kez daha dene.
            lock.withLock { if (device === dev) device = null; device ?: connect(context.applicationContext) }.send(method, args)
        }
    }

    suspend fun state(context: Context): BulbState {
        val r = call(context, "get_prop", "power", "bright", "ct", "rgb", "color_mode", "hue", "sat", "delayoff") as JSONArray
        fun int(i: Int, d: Int) = r.optString(i).toIntOrNull() ?: d
        return BulbState(
            power = r.optString(0) == "on",
            bright = int(1, 50), ct = int(2, 4000), rgb = int(3, 0xFFFFFF),
            mode = int(4, 2), hue = int(5, 0), sat = int(6, 100), delayOff = int(7, 0),
        )
    }

    private suspend fun connect(context: Context): MiioDevice = try {
        findDevice(context)
    } finally {
        _phase.value = null
    }

    private suspend fun findDevice(context: Context): MiioDevice {
        val token = Store.token(context) ?: throw NeedTokenException()
        val candidates = listOfNotNull(Store.manualIp(context), Store.ip(context)).distinct()
        val known = firstAnswering(candidates) { ip ->
            _phase.value = ConnectPhase.TryingIp(ip)
            MiioDevice(InetAddress.getByName(ip), token, wifiNetwork(context)).takeIf { verify(it) }
        }
        if (known != null) return adopt(context, known)
        _phase.value = ConnectPhase.Scanning
        // Ağ burada okunur: Wi-Fi yukarıdaki denemeler sırasında gelmiş olabilir.
        val network = wifiNetwork(context)
        // Son IP de elenmez; ampul ilk denemeleri kaçırıp taramaya yanıt vermiş olabilir.
        val found = Discovery.responders(context, network)
        android.util.Log.i("Yeelight", "found=$found network=$network")
        val match = coroutineScope {
            found.map { addr -> async(Dispatchers.IO) { MiioDevice(addr, token, network).takeIf { verify(it) } } }
                .awaitAll().firstOrNull()
        }
        return match?.let { adopt(context, it) }
            ?: throw MiioException(if (found.isEmpty()) "Ağda miIO cihazı bulunamadı. Telefon ampulle aynı Wi-Fi'de mi?"
                                   else "Ampul bulunamadı ya da token yanlış.")
    }

    private fun verify(dev: MiioDevice): Boolean = try {
        val info = dev.send("miIO.info", timeoutMs = 1500) as? JSONObject
        val m = info?.optString("model").orEmpty()
        android.util.Log.i("Yeelight", "verify ${dev.address}: $m")
        if (m.startsWith("yeelink.light")) { model = m; true } else false
    } catch (e: Exception) { android.util.Log.w("Yeelight", "verify ${dev.address}", e); false }

    private fun adopt(context: Context, dev: MiioDevice): MiioDevice {
        device = dev
        Store.saveIp(context, dev.address.hostAddress)
        return dev
    }
}
