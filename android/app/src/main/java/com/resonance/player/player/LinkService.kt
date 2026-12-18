package com.resonance.player.player

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import com.resonance.player.MainActivity
import com.resonance.player.R
import com.resonance.player.ResonanceApp

/** Пока служба работает, телефон виден в сети и им можно управлять */
class LinkService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }
        val app = application as ResonanceApp
        getSystemService(NotificationManager::class.java)
            .createNotificationChannel(NotificationChannel(CHANNEL, "Видимость в сети", NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 1, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val off = PendingIntent.getService(
            this, 2, Intent(this, LinkService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_bars)
            .setContentTitle("Телефон виден в сети")
            .setContentText("Устройства в этой Wi-Fi сети могут управлять телефоном")
            .setContentIntent(open)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .addAction(Notification.Action.Builder(null, "Выключить", off).build())
            .build()
        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(NOTIFICATION, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        } else {
            startForeground(NOTIFICATION, notification)
        }
        app.startLink()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        (application as ResonanceApp).stopLink()
        super.onDestroy()
    }

    private companion object {
        const val ACTION_STOP = "com.resonance.player.STOP_LINK"
        const val CHANNEL = "link"
        const val NOTIFICATION = 2001
    }
}
