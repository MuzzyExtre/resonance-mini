package com.resonance.player

import android.Manifest
import android.content.pm.PackageManager
import android.graphics.Color
import androidx.activity.SystemBarStyle
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import com.resonance.player.ui.ResonanceScreen

class MainActivity : ComponentActivity() {
    private val app get() = application as ResonanceApp

    private val audioPermission =
        if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_AUDIO else Manifest.permission.READ_EXTERNAL_STORAGE

    private val permissions = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { app.rescan() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // приложение всегда тёмное — значки в строках состояния и навигации светлые
        enableEdgeToEdge(SystemBarStyle.dark(Color.TRANSPARENT), SystemBarStyle.dark(Color.TRANSPARENT))
        setContent { ResonanceScreen() }
        if (savedInstanceState == null && checkSelfPermission(audioPermission) != PackageManager.PERMISSION_GRANTED) {
            val wanted = if (Build.VERSION.SDK_INT >= 33) {
                arrayOf(audioPermission, Manifest.permission.POST_NOTIFICATIONS)
            } else {
                arrayOf(audioPermission)
            }
            permissions.launch(wanted)
        }
    }

    override fun onStart() {
        super.onStart()
        app.setScreenVisible(true)
        app.rescan()
    }

    override fun onStop() {
        app.setScreenVisible(false)
        super.onStop()
    }
}
