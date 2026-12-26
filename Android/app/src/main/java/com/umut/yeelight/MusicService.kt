package com.umut.yeelight

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder

/** Ekran kapalıyken de mikrofonu dinleyebilmek için ön plan servisi (bildirimde Durdur). */
class MusicService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) { MusicEngine.stop(); stopSelf(); return START_NOT_STICKY }
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Müzik modu", NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 2, Intent(this, MusicService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        val notification = Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_tile)
            .setContentTitle("Müzik modu açık")
            .setContentText("Ampul sese göre renk değiştiriyor")
            .setOngoing(true)
            .setContentIntent(open)
            .addAction(Notification.Action.Builder(null, "Durdur", stop).build())
            .build()
        if (Build.VERSION.SDK_INT >= 30) startForeground(ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE)
        else startForeground(ID, notification)
        MusicEngine.start(this)
        return START_NOT_STICKY
    }

    override fun onDestroy() { MusicEngine.stop(); super.onDestroy() }

    companion object {
        private const val CHANNEL = "music"
        private const val ID = 2
        private const val ACTION_STOP = "stop"

        fun start(context: Context) = context.startForegroundService(Intent(context, MusicService::class.java))
        fun stop(context: Context) { MusicEngine.stop() }
        fun stopSelf(context: Context) { context.stopService(Intent(context, MusicService::class.java)) }
    }
}
