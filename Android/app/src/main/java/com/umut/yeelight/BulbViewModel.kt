package com.umut.yeelight

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

data class Scene(val name: String, val emoji: String, val params: List<Any>)

val SCENES = listOf(
    Scene("Okuma", "📖", listOf("ct", 4500, 100)),
    Scene("Rahat", "🛋️", listOf("ct", 2700, 60)),
    Scene("Gece", "🌙", listOf("ct", 1700, 1)),
    Scene("Film", "🎬", listOf("color", 0x2040FF, 12)),
    Scene("Romantik", "💗", listOf("color", 0xFF3C8C, 40)),
    Scene("Gün batımı", "🌇", listOf("color", 0xFF6A00, 70)),
    Scene("Mum", "🕯️", listOf("cf", 0, 0, "800,2,2100,50,800,2,2100,30,1200,2,2100,80,600,2,2100,40")),
    Scene("Disko", "🪩", listOf("cf", 0, 0, "500,1,16711680,100,500,1,65280,100,500,1,255,100,500,1,16776960,100")),
    Scene("Nefes", "🫧", listOf("cf", 0, 0, "2500,1,3355647,100,2500,1,3355647,5")),
    Scene("Gün doğumu", "🌅", listOf("cf", 3, 1, "50,1,16731392,1,360000,2,1700,10,540000,2,2700,100")),
)

data class UiState(
    val connecting: Boolean = true,
    val connected: Boolean = false,
    val needToken: Boolean = false,
    val message: String? = null,
    val phase: ConnectPhase? = null,
    val info: String? = null,
    val bulb: BulbState = BulbState(),
)

class BulbViewModel(app: Application) : AndroidViewModel(app) {
    private val ctx get() = getApplication<Application>()
    private val _ui = MutableStateFlow(UiState(needToken = Store.token(app) == null, connecting = Store.token(app) != null))
    val ui: StateFlow<UiState> = _ui

    // Kaydırıcılar: yalnızca en son değer gönderilir, ampulü komut yağmuruna tutmamak için.
    private val live = Channel<Pair<String, List<Any>>>(Channel.CONFLATED)

    private var refreshJob: Job? = null

    init {
        viewModelScope.launch {
            for ((method, params) in live) {
                run(method, params, refreshAfter = false)
                delay(250)
            }
        }
        viewModelScope.launch {
            Bulb.phase.collect { phase -> _ui.update { it.copy(phase = phase) } }
        }
        if (!_ui.value.needToken) refresh()
    }

    /** Açılışta hem init hem ON_RESUME çağırır; süren deneme varken ikincisi başlatılmaz. */
    fun refresh() {
        if (refreshJob?.isActive == true) return
        refreshJob = viewModelScope.launch { loadState() }
    }

    private suspend fun loadState() {
        _ui.update { it.copy(connecting = !it.connected, message = null) }
        try {
            val s = Bulb.state(ctx).also { TimerNotice.sync(ctx, it.delayOff) }
            _ui.update { it.copy(connecting = false, connected = true, bulb = s, message = null) }
        } catch (e: NeedTokenException) {
            _ui.update { it.copy(connecting = false, connected = false, needToken = true) }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            _ui.update { it.copy(connecting = false, connected = false, message = e.message ?: "Bağlantı hatası") }
        }
    }

    private suspend fun run(method: String, params: List<Any>, refreshAfter: Boolean = true): Boolean = try {
        Bulb.call(ctx, method, *params.toTypedArray())
        _ui.update { it.copy(connected = true, message = null) }
        if (refreshAfter) { delay(350); val s = Bulb.state(ctx); TimerNotice.sync(ctx, s.delayOff); _ui.update { it.copy(bulb = s) } }
        true
    } catch (e: NeedTokenException) {
        _ui.update { it.copy(needToken = true) }; false
    } catch (e: Exception) {
        _ui.update { it.copy(message = e.message ?: "Komut gönderilemedi") }; false
    }

    private fun local(change: (BulbState) -> BulbState) = _ui.update { it.copy(bulb = change(it.bulb)) }

    fun togglePower() {
        val on = !_ui.value.bulb.power
        local { it.copy(power = on) }
        viewModelScope.launch { run("set_power", listOf(if (on) "on" else "off", "smooth", 500)) }
    }

    fun brightness(value: Int, final: Boolean) {
        local { it.copy(bright = value) }
        live.trySend("set_bright" to listOf(value, if (final) "smooth" else "sudden", if (final) 200 else 30))
    }

    fun colorTemp(value: Int, final: Boolean) {
        local { it.copy(ct = value, mode = 2) }
        live.trySend("set_ct_abx" to listOf(value, if (final) "smooth" else "sudden", if (final) 200 else 30))
    }

    fun hsv(hue: Int, sat: Int, final: Boolean) {
        local { it.copy(hue = hue, sat = sat, mode = 3) }
        live.trySend("set_hsv" to listOf(hue, sat, if (final) "smooth" else "sudden", if (final) 200 else 30))
    }

    fun rgb(color: Int) {
        local { it.copy(rgb = color, mode = 1) }
        viewModelScope.launch { run("set_rgb", listOf(color, "smooth", 300)) }
    }

    fun scene(scene: Scene) {
        local { it.copy(power = true) }
        viewModelScope.launch { run("set_scene", scene.params) }
    }

    fun timer(minutes: Int) = viewModelScope.launch {
        val ok = if (minutes > 0) run("cron_add", listOf(0, minutes)) else run("cron_del", listOf(0))
        val left = _ui.value.bulb.delayOff
        val info = when {
            !ok -> null
            minutes == 0 -> "Otomatik kapatma iptal edildi."
            left > 0 -> "Ampule yazıldı: ${left} dk sonra kendini kapatacak (telefon kapalı olsa da)."
            else -> null
        }
        _ui.update { it.copy(info = info, message = if (ok && minutes > 0 && left == 0) "Ampul zamanlayıcıyı onaylamadı." else it.message) }
        delay(6000)
        _ui.update { if (it.info == info) it.copy(info = null) else it }
    }

    /** Zamanlayıcı kuruluyken kalan süreyi güncel tutmak için. */
    suspend fun quietRefresh() {
        try {
            val s = Bulb.state(ctx)
            TimerNotice.sync(ctx, s.delayOff)
            _ui.update { it.copy(bulb = s, connected = true) }
        } catch (_: Exception) { }
    }

    fun saveSettings(tokenHex: String, manualIp: String) {
        val clean = tokenHex.trim().lowercase()
        if (clean.isNotEmpty()) Store.saveToken(ctx, ByteArray(16) { clean.substring(it * 2, it * 2 + 2).toInt(16).toByte() })
        Store.saveManualIp(ctx, manualIp.trim().ifEmpty { null })
        // Eski ayarlarla süren deneme, yeni ayarlarla yapılacak denemeyi engellemesin.
        refreshJob?.cancel()
        Bulb.forget()
        _ui.update { it.copy(needToken = Store.token(ctx) == null, connected = false) }
        if (!_ui.value.needToken) refresh()
    }

    fun hasToken() = Store.token(ctx) != null
    fun manualIp() = Store.manualIp(ctx).orEmpty()
}
