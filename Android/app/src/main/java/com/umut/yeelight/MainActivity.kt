package com.umut.yeelight

import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Timer
import androidx.compose.material.icons.filled.WbSunny
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

private val Bg = Color(0xFF10141C)
internal val Card = Color(0xFF1A2030)
internal val Muted = Color(0xFF8A94A8)
internal val Accent = Color(0xFFFFB938)

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        val wanted = buildList {
            if (Build.VERSION.SDK_INT >= 33) add("android.permission.POST_NOTIFICATIONS")
            if (Build.VERSION.SDK_INT >= 37) add("android.permission.ACCESS_LOCAL_NETWORK")
        }.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (wanted.isNotEmpty())
            registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { }.launch(wanted.toTypedArray())
        setContent {
            MaterialTheme(colorScheme = darkColorScheme(primary = Accent, surface = Card, background = Bg)) {
                Surface(Modifier.fillMaxSize(), color = Bg) { App() }
            }
        }
    }
}

fun ctColor(ct: Int): Color {
    val warm = Color(0xFFFF8A2A); val mid = Color(0xFFFFE2B8); val cool = Color(0xFFDCE8FF)
    return if (ct < 4000) lerp(warm, mid, (ct - 1700) / 2300f) else lerp(mid, cool, (ct - 4000) / 2500f)
}

private fun lerp(a: Color, b: Color, t: Float) = androidx.compose.ui.graphics.lerp(a, b, t.coerceIn(0f, 1f))

fun BulbState.color(): Color = when (mode) {
    1 -> Color(0xFF000000 or rgb.toLong())
    3 -> Color.hsv(hue.toFloat(), sat / 100f, 1f)
    else -> ctColor(ct)
}

@Composable
fun App(vm: BulbViewModel = viewModel()) {
    val ui by vm.ui.collectAsStateWithLifecycle()
    var settings by remember { mutableStateOf(false) }
    var tab by rememberSaveable { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { if (!ui.needToken) vm.refresh() }

    if (settings || ui.needToken) {
        SettingsDialog(
            hasToken = vm.hasToken(), ip = vm.manualIp(),
            onDismiss = { settings = false },
            onSave = { t, ip -> vm.saveSettings(t, ip); settings = false },
        )
    }

    val b = ui.bulb
    val enabled = ui.connected && b.power

    Column(
        Modifier.fillMaxSize().systemBarsPadding().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text("Yeelight", fontSize = 26.sp, fontWeight = FontWeight.SemiBold, color = Color.White)
                val status = when {
                    ui.connecting -> connectingText(ui.phase)
                    ui.connected -> (if (b.power) "Açık • %${b.bright}" else "Kapalı") + (Bulb.address?.let { " • $it" } ?: "")
                    else -> ui.message ?: "Bağlı değil"
                }
                Text(status, color = if (!ui.connected && !ui.connecting) Color(0xFFFF8A80) else Muted, fontSize = 13.sp)
            }
            IconButton(onClick = { vm.refresh() }) { Icon(Icons.Default.Refresh, "Yenile", tint = Muted) }
            IconButton(onClick = { settings = true }) { Icon(Icons.Default.Settings, "Ayarlar", tint = Muted) }
        }
        if (ui.connected && ui.message != null)
            Text(ui.message!!, color = Color(0xFFFF8A80), fontSize = 12.sp, modifier = Modifier.padding(top = 4.dp))

        PowerButton(on = b.power && ui.connected, color = b.color(), bright = b.bright, connecting = ui.connecting) {
            if (ui.connected) vm.togglePower() else vm.refresh()
        }

        // Parlaklık
        SectionCard {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Default.WbSunny, null, tint = Muted, modifier = Modifier.size(18.dp))
                Text("  Parlaklık", color = Color.White, modifier = Modifier.weight(1f))
                Text("%${b.bright}", color = Muted)
            }
            GradientSlider(
                value = (b.bright - 1) / 99f, enabled = enabled,
                brush = Brush.horizontalGradient(listOf(Color(0xFF2A2F3A), b.color())),
                onChange = { v, final -> vm.brightness(1 + (v * 99).roundToInt(), final) },
            )
        }

        // Sekmeler
        val tabs = listOf("Beyaz", "Renk", "Sahne", "Müzik")
        Row(Modifier.fillMaxWidth().padding(top = 14.dp).clip(RoundedCornerShape(14.dp)).background(Card).padding(4.dp)) {
            tabs.forEachIndexed { i, name ->
                Box(
                    Modifier.weight(1f).clip(RoundedCornerShape(10.dp))
                        .background(if (tab == i) Color(0xFF2C3447) else Color.Transparent)
                        .clickable { tab = i }.padding(vertical = 10.dp),
                    contentAlignment = Alignment.Center,
                ) { Text(name, color = if (tab == i) Color.White else Muted, fontWeight = FontWeight.Medium) }
            }
        }

        when (tab) {
            0 -> SectionCard {
                Row {
                    Text("Renk sıcaklığı", color = Color.White, modifier = Modifier.weight(1f))
                    Text("${b.ct} K", color = Muted)
                }
                GradientSlider(
                    value = (b.ct - 1700) / 4800f, enabled = enabled,
                    brush = Brush.horizontalGradient(listOf(ctColor(1700), ctColor(4000), ctColor(6500))),
                    onChange = { v, final -> vm.colorTemp((1700 + v * 4800).roundToInt() / 50 * 50, final) },
                )
                Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf("Sıcak" to 2700, "Doğal" to 4000, "Gün ışığı" to 5000, "Soğuk" to 6500).forEach { (n, k) ->
                        Chip(n, ctColor(k), Modifier.weight(1f), enabled) { vm.colorTemp(k, true) }
                    }
                }
            }
            1 -> SectionCard {
                ColorWheel(
                    hue = b.hue, sat = b.sat, enabled = enabled,
                    modifier = Modifier.fillMaxWidth(0.82f).aspectRatio(1f).align(Alignment.CenterHorizontally),
                    onChange = { h, s, final -> vm.hsv(h, s, final) },
                )
                Spacer(Modifier.height(14.dp))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    listOf(0xFF0000, 0xFF7A00, 0xFFD800, 0x30FF30, 0x00E5FF, 0x2050FF, 0x9B30FF, 0xFF3CB4).forEach { c ->
                        Box(
                            Modifier.size(30.dp).clip(CircleShape).background(Color(0xFF000000 or c.toLong()))
                                .clickable(enabled = enabled) { vm.rgb(c) }
                        )
                    }
                }
            }
            3 -> MusicPanel(enabled = ui.connected, onStopped = { vm.refresh() })
            else -> SectionCard {
                LazyVerticalGrid(
                    columns = GridCells.Fixed(3), modifier = Modifier.heightIn(max = 400.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    items(SCENES) { s ->
                        Column(
                            Modifier.clip(RoundedCornerShape(12.dp)).background(Color(0xFF242B3B))
                                .clickable(enabled = ui.connected) { vm.scene(s) }.padding(vertical = 12.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            Text(s.emoji, fontSize = 24.sp)
                            Text(s.name, color = Color.White, fontSize = 12.sp)
                        }
                    }
                }
            }
        }

        // Zamanlayıcı
        SectionCard {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Default.Timer, null, tint = Muted, modifier = Modifier.size(18.dp))
                Text("  Otomatik kapat", color = Color.White, modifier = Modifier.weight(1f))
                if (b.delayOff > 0) Text("${b.delayOff} dk kaldı", color = Accent, fontSize = 13.sp)
            }
            Row(Modifier.fillMaxWidth().padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                listOf(15, 30, 60, 120).forEach { m ->
                    Chip(if (m < 60) "$m dk" else "${m / 60} sa", Color(0xFF2C3447), Modifier.weight(1f), enabled) { vm.timer(m) }
                }
                if (b.delayOff > 0) Chip("İptal", Color(0xFF4A3440), Modifier.weight(1f), ui.connected) { vm.timer(0) }
            }
            val hint = when {
                ui.info != null -> ui.info
                ui.connected && !b.power -> "Zamanlayıcı için önce ampulü aç."
                b.delayOff > 0 -> "Ampulün içine kurulu; telefon kapalı olsa da çalışır. Bildirimden iptal edebilirsin."
                else -> "Süre seçince ampule yazılır, süre dolunca ampul kendini kapatır."
            }
            Text(hint!!, color = if (ui.info != null) Accent else Muted, fontSize = 12.sp, modifier = Modifier.padding(top = 10.dp))
        }
        // Zamanlayıcı kuruluyken kalan süreyi ekranda akıt.
        if (b.delayOff > 0) LaunchedEffect(b.delayOff) {
            kotlinx.coroutines.delay(30_000); vm.quietRefresh()
        }
        Spacer(Modifier.height(24.dp))
    }
}

@Composable
private fun PowerButton(on: Boolean, color: Color, bright: Int, connecting: Boolean, onClick: () -> Unit) {
    val glow by animateColorAsState(if (on) color else Color(0xFF2A3040), label = "glow")
    val alpha = if (on) 0.25f + 0.55f * bright / 100f else 0f
    Box(Modifier.padding(vertical = 22.dp).size(210.dp), contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            drawCircle(Brush.radialGradient(listOf(glow.copy(alpha = alpha), Color.Transparent)), radius = size.minDimension / 2)
        }
        Box(
            Modifier.size(140.dp).clip(CircleShape)
                .background(if (on) glow else Color(0xFF1E2432))
                .border(2.dp, if (on) Color.White.copy(alpha = 0.5f) else Color(0xFF343C50), CircleShape)
                .clickable(onClick = onClick),
            contentAlignment = Alignment.Center,
        ) {
            if (connecting) CircularProgressIndicator(color = Accent, strokeWidth = 3.dp)
            else Icon(Icons.Default.PowerSettingsNew, "Aç/Kapat", Modifier.size(58.dp),
                tint = if (on) Color(0xFF1A1A1A) else Color(0xFF8A94A8))
        }
    }
}

@Composable
internal fun SectionCard(content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier.fillMaxWidth().padding(top = 14.dp).clip(RoundedCornerShape(18.dp)).background(Card).padding(16.dp),
        content = content,
    )
}

@Composable
internal fun Chip(text: String, color: Color, modifier: Modifier, enabled: Boolean, onClick: () -> Unit) {
    val dark = color.red * 0.3f + color.green * 0.59f + color.blue * 0.11f > 0.6f
    Box(
        modifier.clip(RoundedCornerShape(10.dp)).background(color.copy(alpha = if (enabled) 1f else 0.35f))
            .clickable(enabled = enabled, onClick = onClick).padding(vertical = 9.dp),
        contentAlignment = Alignment.Center,
    ) { Text(text, fontSize = 12.sp, color = if (dark) Color(0xFF1A1A1A) else Color.White, maxLines = 1) }
}

/** Kalın, renk geçişli kaydırıcı; sürüklerken canlı, bırakınca son değer gönderilir. */
@Composable
internal fun GradientSlider(value: Float, enabled: Boolean, brush: Brush, onChange: (Float, Boolean) -> Unit) {
    var width by remember { mutableFloatStateOf(1f) }
    var drag by remember { mutableStateOf<Float?>(null) }
    val v = (drag ?: value).coerceIn(0f, 1f)
    val latest by rememberUpdatedState(onChange)
    Box(
        Modifier.fillMaxWidth().padding(top = 12.dp).height(34.dp).clip(RoundedCornerShape(17.dp))
            .background(brush, alpha = if (enabled) 1f else 0.3f)
            .onSize { width = it }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                detectTapGestures { o -> latest((o.x / width).coerceIn(0f, 1f), true) }
            }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                detectHorizontalDragGestures(
                    onDragStart = { o -> drag = (o.x / width).coerceIn(0f, 1f) },
                    onDragEnd = { drag?.let { latest(it, true) }; drag = null },
                    onDragCancel = { drag = null },
                ) { change, _ ->
                    drag = (change.position.x / width).coerceIn(0f, 1f); latest(drag!!, false)
                }
            },
    ) {
        Canvas(Modifier.fillMaxSize()) {
            val r = size.height / 2 - 4.dp.toPx()
            val x = r + 4.dp.toPx() + v * (size.width - 2 * (r + 4.dp.toPx()))
            drawCircle(Color.White, r, Offset(x, size.height / 2))
            drawCircle(Color.Black.copy(alpha = 0.15f), r, Offset(x, size.height / 2), style = Stroke(1.5.dp.toPx()))
        }
    }
}

@Composable
private fun ColorWheel(hue: Int, sat: Int, enabled: Boolean, modifier: Modifier, onChange: (Int, Int, Boolean) -> Unit) {
    var drag by remember { mutableStateOf<Pair<Int, Int>?>(null) }
    val latest by rememberUpdatedState(onChange)
    val (h, s) = drag ?: (hue to sat)
    fun pick(o: Offset, w: Float): Pair<Int, Int> {
        val c = w / 2
        val ang = Math.toDegrees(atan2((o.y - c).toDouble(), (o.x - c).toDouble())).let { if (it < 0) it + 360 else it }
        val dist = (hypot(o.x - c, o.y - c) / c).coerceIn(0f, 1f)
        return ang.roundToInt() % 360 to (dist * 100).roundToInt()
    }
    var width by remember { mutableFloatStateOf(1f) }
    Box(
        modifier.onSize { width = it }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                detectTapGestures { o -> pick(o, width).let { latest(it.first, it.second, true) } }
            }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                detectDragGestures(
                    onDragStart = { o -> drag = pick(o, width) },
                    onDragEnd = { drag?.let { latest(it.first, it.second, true) }; drag = null },
                    onDragCancel = { drag = null },
                ) { change, _ ->
                    val p = pick(change.position, width); drag = p; latest(p.first, p.second, false)
                }
            },
    ) {
        Canvas(Modifier.fillMaxSize()) {
            val r = min(size.width, size.height) / 2
            val a = if (enabled) 1f else 0.3f
            drawCircle(Brush.sweepGradient((0..12).map { Color.hsv(it * 30f % 360, 1f, 1f) }), r, alpha = a)
            drawCircle(Brush.radialGradient(listOf(Color.White, Color.White.copy(alpha = 0f)), center, r), r, alpha = a)
            val rad = Math.toRadians(h.toDouble())
            val p = Offset(center.x + (cos(rad) * r * s / 100).toFloat(), center.y + (sin(rad) * r * s / 100).toFloat())
            drawCircle(Color.hsv(h.toFloat(), s / 100f, 1f), 13.dp.toPx(), p)
            drawCircle(Color.White, 13.dp.toPx(), p, style = Stroke(3.dp.toPx()))
        }
    }
}

private fun Modifier.onSize(block: (Float) -> Unit) =
    this.then(Modifier.onGloballyPositioned { block(it.size.width.toFloat()) })

@Composable
private fun SettingsDialog(hasToken: Boolean, ip: String, onDismiss: () -> Unit, onSave: (String, String) -> Unit) {
    var token by remember { mutableStateOf("") }
    var manual by remember { mutableStateOf(ip) }
    val tokenOk = token.trim().matches(Regex("[0-9a-fA-F]{32}"))
    val canSave = tokenOk || (hasToken && token.isBlank())
    AlertDialog(
        onDismissRequest = { if (hasToken) onDismiss() },
        title = { Text("Ampul ayarları") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    if (hasToken) "Token kayıtlı. Değiştirmek için yenisini gir, boş bırakırsan aynısı kalır."
                    else "32 karakterlik miIO token'ını gir (bilgisayardaki panelde kullandığın token).",
                    fontSize = 13.sp, color = Muted,
                )
                OutlinedTextField(
                    value = token, onValueChange = { token = it.filter { c -> !c.isWhitespace() }.take(32) },
                    label = { Text("Token") }, singleLine = true,
                    isError = token.isNotEmpty() && !tokenOk,
                )
                OutlinedTextField(
                    value = manual, onValueChange = { manual = it.trim() },
                    label = { Text("IP (isteğe bağlı)") }, placeholder = { Text("Otomatik bul") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                )
            }
        },
        confirmButton = { TextButton(enabled = canSave, onClick = { onSave(token, manual) }) { Text("Kaydet") } },
        dismissButton = { if (hasToken) TextButton(onClick = onDismiss) { Text("Vazgeç") } },
    )
}
