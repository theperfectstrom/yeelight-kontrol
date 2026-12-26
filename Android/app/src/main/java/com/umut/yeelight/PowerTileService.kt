package com.umut.yeelight

import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/** Bildirim panelindeki "Ampul" hızlı ayar kutucuğu: dokununca aç/kapat. */
class PowerTileService : TileService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    override fun onStartListening() {
        scope.launch { show(runCatching { Bulb.state(this@PowerTileService).power }.getOrNull()) }
    }

    override fun onClick() {
        val tile = qsTile ?: return
        val on = tile.state != Tile.STATE_ACTIVE
        show(on)
        scope.launch {
            val ok = runCatching { Bulb.call(this@PowerTileService, "set_power", if (on) "on" else "off", "smooth", 500) }.isSuccess
            if (!ok) show(null)
        }
    }

    private fun show(on: Boolean?) {
        val tile = qsTile ?: return
        tile.state = when (on) { true -> Tile.STATE_ACTIVE; false -> Tile.STATE_INACTIVE; null -> Tile.STATE_INACTIVE }
        if (android.os.Build.VERSION.SDK_INT >= 29) tile.subtitle = when (on) { true -> "Açık"; false -> "Kapalı"; null -> "Bağlanamadı" }
        tile.updateTile()
    }

    override fun onDestroy() { scope.cancel(); super.onDestroy() }
}
