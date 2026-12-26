package com.umut.yeelight

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.abs

/** Ampule yazılan otomatik kapatmayı geri sayan bildirimle gösterir (sayımı ampul tutar, bildirim yalnızca bilgi). */
object TimerNotice {
    private const val CHANNEL = "timer"
    private const val ID = 1

    private fun prefs(c: Context) = c.getSharedPreferences("yeelight", Context.MODE_PRIVATE)

    /** Ampulün bildirdiği kalan dakikaya göre bildirimi günceller; 0 ise kaldırır. */
    fun sync(context: Context, minutesLeft: Int) {
        val nm = context.getSystemService(NotificationManager::class.java) ?: return
        if (minutesLeft <= 0) {
            nm.cancel(ID); prefs(context).edit().remove("timer_end").apply(); return
        }
        val end = System.currentTimeMillis() + minutesLeft * 60_000L
        val shown = prefs(context).getLong("timer_end", 0)
        // Ampul dakika hassasiyetinde bildiriyor; aynı zamanlayıcı için bildirimi her yenilemede baştan kurma.
        if (shown != 0L && abs(shown - end) < 90_000 && shown > System.currentTimeMillis()) return
        prefs(context).edit().putLong("timer_end", end).apply()

        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Otomatik kapatma", NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val cancel = PendingIntent.getBroadcast(context, 1, Intent(context, CancelTimerReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
        val time = SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date(end))
        val notification = Notification.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_tile)
            .setContentTitle("Ampul $time'de kapanacak")
            .setContentText("Otomatik kapatma ampulde kurulu")
            .setWhen(end).setShowWhen(true)
            .setUsesChronometer(true).setChronometerCountDown(true)
            .setTimeoutAfter(end - System.currentTimeMillis())
            .setOngoing(true).setOnlyAlertOnce(true)
            .setContentIntent(open)
            .addAction(Notification.Action.Builder(null, "İptal", cancel).build())
            .build()
        try { nm.notify(ID, notification) } catch (_: SecurityException) { }
    }
}

class CancelTimerReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        val app = context.applicationContext
        CoroutineScope(Dispatchers.IO).launch {
            try {
                Bulb.call(app, "cron_del", 0)
                TimerNotice.sync(app, 0)
            } catch (_: Exception) {
            } finally { pending.finish() }
        }
    }
}
