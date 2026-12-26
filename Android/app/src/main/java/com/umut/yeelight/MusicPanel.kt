package com.umut.yeelight

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlin.math.roundToInt

private fun prefs(c: Context) = c.getSharedPreferences("yeelight", Context.MODE_PRIVATE)

@Composable
fun MusicPanel(enabled: Boolean, onStopped: () -> Unit) {
    val context = LocalContext.current
    val m by MusicEngine.ui.collectAsStateWithLifecycle()
    var style by remember {
        mutableStateOf(runCatching { MusicStyle.valueOf(prefs(context).getString("music_style", null)!!) }.getOrDefault(MusicEngine.style))
    }
    var sensitivity by remember { mutableFloatStateOf(prefs(context).getFloat("music_sens", MusicEngine.sensitivity)) }
    var maxBright by remember { mutableFloatStateOf(prefs(context).getFloat("music_bright", MusicEngine.maxBright)) }
    var picked by remember {
        mutableStateOf(prefs(context).getString("music_palette", "").orEmpty().split(",").mapNotNull { it.toIntOrNull() }
            .filter { it in MUSIC_COLORS.indices }.toSet())
    }
    LaunchedEffect(style, sensitivity, maxBright, picked) {
        MusicEngine.style = style; MusicEngine.sensitivity = sensitivity; MusicEngine.maxBright = maxBright
        MusicEngine.palette = picked.sorted().map { MUSIC_COLORS[it] }
        prefs(context).edit().putString("music_style", style.name).putFloat("music_sens", sensitivity)
            .putFloat("music_bright", maxBright).putString("music_palette", picked.sorted().joinToString(",")).apply()
    }
    var wasRunning by remember { mutableStateOf(m.running) }
    LaunchedEffect(m.running) { if (wasRunning && !m.running) onStopped(); wasRunning = m.running }

    var denied by remember { mutableStateOf(false) }
    val askMic = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
        denied = !ok
        if (ok) MusicService.start(context)
    }

    SectionCard {
        // Canlı önizleme: ampule giden renk ve ses seviyesi
        val live = Color.hsv(m.hue.toFloat(), m.sat / 100f, 1f)
        val shown by animateColorAsState(if (m.running) live else Color(0xFF2A3040), tween(80), label = "live")
        val level by animateFloatAsState(if (m.running) m.level else 0f, tween(60), label = "level")
        Box(
            Modifier.fillMaxWidth().height(86.dp).clip(RoundedCornerShape(14.dp))
                .background(Brush.horizontalGradient(listOf(shown.copy(alpha = 0.25f + 0.75f * m.bright / 100f), Color(0xFF151A26)))),
            contentAlignment = Alignment.CenterStart,
        ) {
            Column(Modifier.padding(horizontal = 16.dp)) {
                Text(if (m.running) (m.status ?: "") else "Müzik modu kapalı", color = Color.White, fontWeight = FontWeight.Medium)
                Spacer(Modifier.height(10.dp))
                Box(Modifier.fillMaxWidth().height(8.dp).clip(RoundedCornerShape(4.dp)).background(Color(0x33FFFFFF))) {
                    Box(Modifier.fillMaxWidth(level.coerceIn(0f, 1f)).fillMaxHeight().background(if (m.beat) Color.White else shown))
                }
            }
        }

        Spacer(Modifier.height(14.dp))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            MusicStyle.entries.forEach { s ->
                Column(
                    Modifier.weight(1f).clip(RoundedCornerShape(12.dp))
                        .background(if (style == s) Color(0xFF3A4560) else Color(0xFF242B3B))
                        .clickable { style = s }.padding(vertical = 10.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(s.emoji, fontSize = 20.sp)
                    Text(s.title, color = if (style == s) Color.White else Muted, fontSize = 12.sp)
                }
            }
        }

        Row(Modifier.padding(top = 16.dp)) {
            Text("Renkler", color = Color.White, modifier = Modifier.weight(1f))
            Text(if (picked.isEmpty()) "Otomatik" else "${picked.size} renk", color = Muted)
        }
        Row(Modifier.fillMaxWidth().padding(top = 10.dp), horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically) {
            // Otomatik: seçimi temizler, tüm renkler kullanılır.
            Box(
                Modifier.size(26.dp).clip(CircleShape)
                    .background(Brush.sweepGradient((0..6).map { Color.hsv(it * 60f % 360, 1f, 1f) }))
                    .border(if (picked.isEmpty()) 3.dp else 0.dp, Color.White, CircleShape)
                    .clickable { picked = emptySet() },
            )
            MUSIC_COLORS.forEachIndexed { i, c ->
                val selected = i in picked
                Box(
                    Modifier.size(if (selected) 26.dp else 22.dp).clip(CircleShape)
                        .background(Color.hsv(c.hue.toFloat(), c.sat / 100f, 1f))
                        .border(if (selected) 3.dp else 1.dp, if (selected) Color.White else Color(0x33FFFFFF), CircleShape)
                        .clickable { picked = if (selected) picked - i else picked + i },
                    contentAlignment = Alignment.Center,
                ) { if (selected) Text("✓", fontSize = 12.sp, color = if (c.sat == 0) Color.Black else Color.White) }
            }
        }
        Text(
            when (picked.size) {
                0 -> "Tüm renkler kullanılır."
                1 -> "Tek renk: renk sabit, sadece parlaklık müzikle atar."
                else -> "Yalnızca seçili renkler arasında geçiş yapılır."
            },
            color = Muted, fontSize = 12.sp, modifier = Modifier.padding(top = 8.dp),
        )

        Row(Modifier.padding(top = 16.dp)) {
            Text("Parlaklık", color = Color.White, modifier = Modifier.weight(1f))
            Text("%${(maxBright * 100).roundToInt()}", color = Muted)
        }
        GradientSlider(
            value = (maxBright - 0.05f) / 0.95f, enabled = true,
            brush = Brush.horizontalGradient(listOf(Color(0xFF2A2F3A), Color.hsv(m.hue.toFloat(), 0.6f, 1f))),
            onChange = { v, _ -> maxBright = 0.05f + v * 0.95f },
        )

        Row(Modifier.padding(top = 16.dp)) {
            Text("Hassasiyet", color = Color.White, modifier = Modifier.weight(1f))
            Text("%${(sensitivity * 100).roundToInt()}", color = Muted)
        }
        GradientSlider(
            value = sensitivity, enabled = true,
            brush = Brush.horizontalGradient(listOf(Color(0xFF2C3447), Accent)),
            onChange = { v, _ -> sensitivity = v },
        )

        Spacer(Modifier.height(14.dp))
        val canStart = enabled || m.running
        Box(
            Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp))
                .background(if (m.running) Color(0xFF5A3445) else Accent.copy(alpha = if (canStart) 1f else 0.35f))
                .clickable(enabled = canStart) {
                    when {
                        m.running -> MusicService.stop(context)
                        context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED -> MusicService.start(context)
                        else -> askMic.launch(Manifest.permission.RECORD_AUDIO)
                    }
                }.padding(vertical = 14.dp),
            contentAlignment = Alignment.Center,
        ) {
            Text(if (m.running) "Durdur" else "Müzik modunu başlat", color = if (m.running) Color.White else Color(0xFF1A1A1A),
                fontWeight = FontWeight.SemiBold)
        }
        val hint = when {
            denied -> "Mikrofon izni verilmedi; müzik modu için gerekli."
            !m.running && m.status != null -> m.status
            m.running -> "Ekranı kapatabilirsin; bildirimden durdurulur. Bitince ampul eski rengine döner."
            else -> "Telefonun mikrofonu sesi dinler, ampul ritme ve frekansa göre renk değiştirir."
        }
        Text(hint!!, color = if (denied || (!m.running && m.status != null)) Color(0xFFFF8A80) else Muted,
            fontSize = 12.sp, modifier = Modifier.padding(top = 10.dp))
    }
}
