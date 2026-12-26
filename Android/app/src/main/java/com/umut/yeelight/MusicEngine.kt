package com.umut.yeelight

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.net.ConnectivityManager
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import java.io.OutputStream
import java.net.Inet4Address
import java.net.ServerSocket
import java.net.Socket
import kotlin.math.PI
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.sqrt
import kotlin.random.Random

data class MusicColor(val name: String, val hue: Int, val sat: Int)

val MUSIC_COLORS = listOf(
    MusicColor("Kırmızı", 0, 100), MusicColor("Turuncu", 25, 100), MusicColor("Sarı", 50, 100),
    MusicColor("Yeşil", 120, 100), MusicColor("Turkuaz", 175, 100), MusicColor("Mavi", 230, 100),
    MusicColor("Mor", 275, 100), MusicColor("Pembe", 320, 100), MusicColor("Beyaz", 0, 0),
)

enum class MusicStyle(val title: String, val emoji: String) {
    DISCO("Disko", "🪩"), SPECTRUM("Spektrum", "🌈"), FLOW("Akış", "🌊"), PULSE("Vuruş", "⚡"),
}

data class MusicUi(
    val running: Boolean = false,
    val status: String? = null,
    val level: Float = 0f,
    val beat: Boolean = false,
    val hue: Int = 0,
    val sat: Int = 100,
    val bright: Int = 0,
)

/**
 * Mikrofonu dinleyip Yeelight "music mode" bağlantısı üzerinden renk akıtır.
 * Music mode: ampule miIO ile set_music [1, telefonIp, port] gönderilir, ampul telefona TCP ile bağlanır
 * ve bu bağlantıdan gelen komutları kota olmadan, yanıt vermeden uygular.
 */
object MusicEngine {
    private val _ui = MutableStateFlow(MusicUi())
    val ui: StateFlow<MusicUi> = _ui

    @Volatile var style = MusicStyle.DISCO
    @Volatile var sensitivity = 0.6f // 0..1
    @Volatile var maxBright = 1f // 0.05..1, müzik modunda en yüksek parlaklık
    @Volatile var palette: List<MusicColor> = emptyList() // boşsa otomatik (tüm renkler)
    @Volatile private var stop = false
    private var thread: Thread? = null

    fun start(context: Context) {
        if (thread?.isAlive == true) return
        stop = false
        val app = context.applicationContext
        thread = Thread({ runSafely(app) }, "music").apply { start() }
    }

    fun stop() { stop = true }

    private fun status(text: String?) = _ui.update { it.copy(status = text) }

    private fun runSafely(context: Context) {
        _ui.update { MusicUi(running = true, status = "Ampule bağlanıyor…") }
        var saved: BulbState? = null
        try {
            saved = runBlocking { Bulb.state(context) }
            if (!saved.power) runBlocking { Bulb.call(context, "set_power", "on", "sudden", 0) }
            loop(context)
        } catch (e: Exception) {
            status(e.message ?: "Müzik modu durdu")
        } finally {
            runCatching { runBlocking { Bulb.call(context, "set_music", 0) } }
            saved?.let { s -> runCatching { runBlocking { restore(context, s) } } }
            _ui.update { it.copy(running = false, level = 0f, beat = false) }
            MusicService.stopSelf(context)
        }
    }

    private suspend fun restore(context: Context, s: BulbState) {
        if (!s.power) { Bulb.call(context, "set_power", "off", "smooth", 500); return }
        when (s.mode) {
            1 -> Bulb.call(context, "set_scene", "color", s.rgb, s.bright)
            3 -> Bulb.call(context, "set_scene", "hsv", s.hue, s.sat, s.bright)
            else -> Bulb.call(context, "set_scene", "ct", s.ct, s.bright)
        }
    }

    private fun phoneIp(context: Context): String {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val link = wifiNetwork(context)?.let { cm.getLinkProperties(it) }
        return link?.linkAddresses?.map { it.address }?.firstOrNull { it is Inet4Address }?.hostAddress
            ?: throw IllegalStateException("Wi-Fi adresi bulunamadı.")
    }

    @SuppressLint("MissingPermission")
    private fun loop(context: Context) {
        val rate = 44100
        val n = 1024
        val minBuf = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val rec = AudioRecord(MediaRecorder.AudioSource.MIC, rate, AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT, max(minBuf, n * 4))
        if (rec.state != AudioRecord.STATE_INITIALIZED) throw IllegalStateException("Mikrofon açılamadı.")

        var server: ServerSocket? = null
        var bulb: Socket? = null
        try {
            rec.startRecording()
            server = ServerSocket(0).apply { soTimeout = 6000 }
            runBlocking { Bulb.call(context, "set_music", 1, phoneIp(context), server.localPort) }
            bulb = server.accept().apply { tcpNoDelay = true }
            val out = bulb.getOutputStream()
            status("Dinliyor 🎵")

            val samples = ShortArray(n)
            val re = FloatArray(n); val im = FloatArray(n)
            val window = FloatArray(n) { (0.5 - 0.5 * cos(2 * PI * it / (n - 1))).toFloat() }
            val a = Analyzer()
            val look = Look()
            var lastSend = 0L
            var cmdId = 1

            while (!stop) {
                var got = 0
                while (got < n && !stop) {
                    val r = rec.read(samples, got, n - got)
                    if (r <= 0) throw IllegalStateException("Mikrofon okunamadı.")
                    got += r
                }
                var sum = 0.0
                for (i in 0 until n) {
                    val v = samples[i] / 32768f
                    sum += v * v
                    re[i] = v * window[i]; im[i] = 0f
                }
                fft(re, im)
                fun band(from: Int, to: Int): Float {
                    var s = 0f
                    for (i in from..to) s += hypot(re[i], im[i])
                    return s / (to - from + 1)
                }
                // ~43 Hz/bin: bas 43–260 Hz, orta 300–2000 Hz, tiz 2–8 kHz
                a.feed(sqrt(sum / n).toFloat(), band(1, 6), band(7, 46), band(47, 186), sensitivity)
                look.step(a, style, palette)
                val bright = (look.bright * maxBright).roundToInt().coerceIn(1, 100)
                _ui.update { it.copy(level = a.level, beat = a.beat, hue = look.hue, sat = look.sat, bright = bright) }

                val now = System.currentTimeMillis()
                if (now - lastSend >= 30 || a.beat) {
                    // set_scene renk+parlaklığı tek komutta, geçişsiz uygular; akıcılığı ~20 Hz gönderim sağlıyor.
                    val params = JSONArray().put("hsv").put(look.hue).put(look.sat).put(bright)
                    send(out, JSONObject().put("id", cmdId++).put("method", "set_scene").put("params", params))
                    lastSend = now
                }
            }
        } finally {
            runCatching { rec.stop() }; rec.release()
            runCatching { bulb?.close() }; runCatching { server?.close() }
        }
    }

    private fun send(out: OutputStream, cmd: JSONObject) {
        out.write((cmd.toString() + "\r\n").toByteArray())
        out.flush()
    }

    /** Ses seviyesi, bant enerjileri ve vuruş — uyarlamalı (ortam gürültüsüne göre kendini ayarlar). */
    class Analyzer {
        var level = 0f; var bass = 0f; var mid = 0f; var treble = 0f; var beat = false
        /** Keskin tepki: zirveleri öne çıkarır, alçak sesleri bastırır. */
        val punch get() = level * level * level
        private var peak = 0.02f
        private var bassAvg = 0f
        private val bandPeak = floatArrayOf(1e-3f, 1e-3f, 1e-3f)
        private var lastBeat = 0L

        fun feed(rms: Float, b: Float, m: Float, t: Float, sensitivity: Float) {
            // Hassasiyet: yüksekse sessiz odada da tepki verir.
            // Geniş aralık: %0 yalnızca yüksek sese, %100 fısıltıya bile tepki verir (logaritmik).
            val gate = 0.02f * Math.pow(10.0, -2.2 * sensitivity).toFloat()
            peak = max(rms, peak * 0.997f).coerceAtLeast(0.01f)
            val raw = if (rms < gate) 0f else ((log10(rms / gate) / max(log10(peak / gate), 0.05f)).coerceIn(0f, 1f))
            val boosted = (raw * (0.5f + sensitivity * 1.0f)).coerceIn(0f, 1f)
            level = if (boosted > level) boosted else level * 0.35f + boosted * 0.65f

            val bands = floatArrayOf(b, m, t)
            for (i in 0..2) bandPeak[i] = max(bands[i], bandPeak[i] * 0.995f).coerceAtLeast(1e-3f)
            bass = b / bandPeak[0]; mid = m / bandPeak[1]; treble = t / bandPeak[2]

            val now = System.currentTimeMillis()
            val threshold = 2.1f - sensitivity * 0.9f
            beat = rms > gate && b > bassAvg * threshold && b > bandPeak[0] * 0.35f && now - lastBeat > 150
            if (beat) lastBeat = now
            bassAvg = bassAvg * 0.95f + b * 0.05f
        }
    }

    /** Analizden ampul rengine: stil başına farklı davranış; palet seçiliyse yalnızca o renkler. */
    class Look {
        var hue = 0; var sat = 100; var bright = 1
        private var h = Random.nextInt(360).toFloat()
        private var s = 100f
        private var flash = 0f
        private var index = 0
        private var phase = 0f

        fun step(a: Analyzer, style: MusicStyle, palette: List<MusicColor>) {
            flash *= 0.45f
            val auto = palette.isEmpty()
            fun jump() { // vuruşta paletteki başka bir renge geç
                if (palette.size > 1) index = (index + 1 + Random.nextInt(palette.size - 1)) % palette.size
                h = palette[index % palette.size].hue.toFloat(); s = palette[index % palette.size].sat.toFloat()
            }
            when (style) {
                MusicStyle.DISCO -> {
                    if (a.beat) { flash = 1f; if (auto) { h = (h + 60 + Random.nextInt(150)) % 360; s = 100f } else jump() }
                    else if (!auto && palette.size == 1) jump()
                    bright = (1 + 49 * a.punch + 50 * flash).roundToInt()
                }
                MusicStyle.SPECTRUM -> {
                    if (auto) {
                        // Bas kırmızı (0°), orta yeşil (120°), tiz mavi (240°): renk çarkında ağırlıklı ortalama.
                        val w = floatArrayOf(a.bass * 1.3f, a.mid, a.treble * 1.2f)
                        val angles = floatArrayOf(0f, 120f, 240f)
                        var x = 0f; var y = 0f
                        for (i in 0..2) { x += w[i] * cos(Math.toRadians(angles[i].toDouble())).toFloat(); y += w[i] * sin(Math.toRadians(angles[i].toDouble())).toFloat() }
                        val target = ((Math.toDegrees(atan2(y, x).toDouble()) + 360) % 360).toFloat()
                        h = blendHue(h, target, 0.8f)
                        s = 60 + 40 * min(1f, hypot(x, y))
                    } else {
                        // Bas → paletin ilk rengi, tiz → son rengi.
                        val total = a.bass * 1.3f + a.mid + a.treble * 1.2f
                        val pos = if (total <= 0f) 0f else (a.mid * 0.5f + a.treble * 1.2f) / total
                        val c = along(palette, pos * (palette.size - 1))
                        h = blendHue(h, c.first, 0.8f); s += (c.second - s) * 0.8f
                    }
                    bright = (1 + 99 * a.punch).roundToInt()
                }
                MusicStyle.FLOW -> {
                    if (auto) { h = (h + 1f + 12f * a.level + if (a.beat) 35f else 0f) % 360; s = 100f }
                    else {
                        // Renkler arasında sesle hızlanan geçiş (360° yerine palet boyunca).
                        phase = (phase + (1f + 12f * a.level + if (a.beat) 35f else 0f) / 90f) % palette.size
                        val c = along(palette + palette.first(), phase)
                        h = c.first; s = c.second
                    }
                    bright = (1 + 99 * a.punch).roundToInt()
                }
                MusicStyle.PULSE -> {
                    if (a.beat) { flash = 1f; if (auto) h = (h + 40) % 360 else jump() }
                    else if (!auto && palette.size == 1) jump()
                    if (auto) s = 100f
                    bright = (1 + 10 * a.punch + 89 * flash).roundToInt()
                }
            }
            hue = h.roundToInt() % 360
            // Vuruş stilinde flaş anı beyaz; renk seçiliyse flaş da o renkte kalır.
            sat = if (style == MusicStyle.PULSE && auto && flash > 0.6f) 0 else s.roundToInt().coerceIn(0, 100)
            bright = bright.coerceIn(1, 100)
        }

        /** Palet üzerinde kesirli konum: iki komşu renk arasında ton ve doygunluk karışımı. */
        private fun along(palette: List<MusicColor>, pos: Float): Pair<Float, Float> {
            val i = pos.toInt().coerceIn(0, palette.size - 1)
            val j = (i + 1).coerceAtMost(palette.size - 1)
            val t = (pos - i).coerceIn(0f, 1f)
            val a = palette[i]; val b = palette[j]
            // Beyaz (doygunluk 0) ile geçişte tonu karşı renkten al, yoksa grilikten geçer.
            val ha = if (a.sat == 0) b.hue.toFloat() else a.hue.toFloat()
            val hb = if (b.sat == 0) a.hue.toFloat() else b.hue.toFloat()
            return blendHue(ha, hb, t) to (a.sat + (b.sat - a.sat) * t)
        }

        private fun blendHue(from: Float, to: Float, t: Float): Float {
            val d = ((to - from + 540) % 360) - 180
            return (from + d * t + 360) % 360
        }
    }


    /** Yerinde, ikinin kuvveti uzunlukta Cooley–Tukey FFT. */
    private fun fft(re: FloatArray, im: FloatArray) {
        val n = re.size
        var j = 0
        for (i in 1 until n) {
            var bit = n shr 1
            while (j and bit != 0) { j = j xor bit; bit = bit shr 1 }
            j = j xor bit
            if (i < j) { var t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t }
        }
        var len = 2
        while (len <= n) {
            val ang = -2 * PI / len
            val wr = cos(ang).toFloat(); val wi = sin(ang).toFloat()
            var i = 0
            while (i < n) {
                var cr = 1f; var ci = 0f
                for (k in 0 until len / 2) {
                    val ur = re[i + k]; val ui = im[i + k]
                    val xr = re[i + k + len / 2] * cr - im[i + k + len / 2] * ci
                    val xi = re[i + k + len / 2] * ci + im[i + k + len / 2] * cr
                    re[i + k] = ur + xr; im[i + k] = ui + xi
                    re[i + k + len / 2] = ur - xr; im[i + k + len / 2] = ui - xi
                    val nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr
                }
                i += len
            }
            len = len shl 1
        }
    }
}
