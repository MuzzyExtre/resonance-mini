package com.resonance.player.ui

import android.appwidget.AppWidgetManager
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Intent
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.OpenInNew
import androidx.compose.material.icons.automirrored.outlined.Send
import androidx.compose.material.icons.outlined.Computer
import androidx.compose.material.icons.outlined.Devices
import androidx.compose.material.icons.outlined.Headphones
import androidx.compose.material.icons.outlined.PersonOutline
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.outlined.SkipNext
import androidx.compose.material.icons.outlined.SkipPrevious
import androidx.compose.material.icons.outlined.Smartphone
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Switch
import androidx.compose.material3.Slider
import kotlin.math.roundToInt
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.resonance.player.net.DeviceState
import com.resonance.player.player.PlayerWidget

@Composable
private fun CardBox(title: String, content: @Composable ColumnScope.() -> Unit) =
    Column(Modifier.padding(12.dp, 6.dp).fillMaxWidth().card().padding(14.dp), Arrangement.spacedBy(10.dp)) {
        Label(title, 15f, weight = FontWeight.Bold)
        content()
    }

@Composable
fun Devices(model: MainViewModel) {
    val peers by model.peers.collectAsStateWithLifecycle()
    val linkOn by model.linkOn.collectAsStateWithLifecycle()
    val following by model.following.collectAsStateWithLifecycle()
    var address by rememberSaveable { mutableStateOf("") }
    val state = rememberLazyListState()

    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(bottom = 12.dp)) {
        item { Head("Локальная сеть", "Устройства", "Пульт, перенос и музыка вместе", Icons.Outlined.Devices, DevicesColor) }
        item {
            CardBox("Видимость в сети") {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Paragraph(
                        if (linkOn) "Этим телефоном можно управлять с других устройств"
                        else "Включите, чтобы управлять этим телефоном с других и отправлять с него музыку",
                        Modifier.weight(1f).padding(end = 12.dp),
                    )
                    Switch(
                        linkOn, model::setLink,
                        colors = SwitchDefaults.colors(checkedTrackColor = LocalAccent.current, checkedThumbColor = Ink, uncheckedTrackColor = TileBack),
                    )
                }
                Label(
                    "Любое устройство в этой Wi-Fi сети сможет управлять телефоном и брать с него музыку",
                    12.5f, color = Faint, lines = 3,
                )
            }
        }
        if (following != null) item { FollowingCard(model) }
        item { Box(Modifier.padding(horizontal = 8.dp)) { Section("Рядом") } }
        if (peers.isEmpty()) item { Paragraph("Ищу устройства в этой сети… На другом устройстве включите видимость.", Modifier.padding(18.dp, 2.dp)) }
        items(peers, key = { it.id }) { peer ->
            val pc = peer.kind == "pc"
            Box(Modifier.padding(horizontal = 8.dp)) {
                LibRow(
                    if (pc) Icons.Outlined.Computer else Icons.Outlined.Smartphone, if (pc) AllColor else QueueColor,
                    peer.name, "${if (pc) "Компьютер" else "Телефон"} · ${peer.host}",
                ) { model.open(peer) }
            }
        }
        item {
            Row(Modifier.padding(18.dp, 14.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                Field(address, "Адрес: 192.168.1.10", Modifier.weight(1f), keyboard = KeyboardType.Uri) { address = it }
                Pill("Открыть", null) { model.addManual(address) }
            }
        }
    }
}

@Composable
private fun FollowingCard(model: MainViewModel) {
    val following by model.following.collectAsStateWithLifecycle()
    val offset by model.offset.collectAsStateWithLifecycle()
    val state = following ?: return
    CardBox("Вместе с ${state.name}") {
        Paragraph(state.note)
        Label("Если слышно эхо, подвиньте: $offset мс", 12.5f, color = Faint)
        SeekBar((offset + 500) / 1000f, "Поправка на эхо") { model.setOffset((it * 1000 - 500).toInt()) }
        Pill("Отключиться", null, onClick = model::stopListening)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun RemoteControl(model: MainViewModel, remote: Remote) {
    val following by model.following.collectAsStateWithLifecycle()
    if (remote.needCode) CodeDialog(remote.error, model::pair, model::close)
    val state = remote.state
    val pc = (state?.kind ?: remote.peer.kind) == "pc"
    val list = rememberLazyListState()
    LazyColumn(Modifier.fillMaxSize().soften(list), list, PaddingValues(bottom = 12.dp)) {
        item {
            Head(
                if (pc) "Компьютер" else "Устройство", state?.name?.ifEmpty { null } ?: remote.peer.name, remote.error ?: remote.peer.host,
                if (pc) Icons.Outlined.Computer else Icons.Outlined.Smartphone, if (pc) AllColor else QueueColor,
            )
        }
        if (following?.peerId == remote.peer.id) item { FollowingCard(model) }
        if (state != null) {
            item { DeviceNow(model, remote, state) }
            item {
                FlowRow(Modifier.padding(14.dp, 8.dp), Arrangement.spacedBy(8.dp), Arrangement.spacedBy(8.dp)) {
                    // весь плеер — нижняя полоса, «Сейчас играет», треки и волны — будет управлять этим устройством
                    Pill("Управлять в плеере", Icons.Outlined.Devices, primary = true) { model.useDevice(remote.peer) }
                    if (state.stream) {
                        Pill("Слушать вместе", Icons.Outlined.Headphones, onClick = model::listenTogether)
                        Pill("Забрать сюда", Icons.Outlined.Smartphone, onClick = model::takeHere)
                    }
                    Pill("Отправить туда", Icons.AutoMirrored.Outlined.Send, onClick = model::sendThere)
                }
            }
            if (remote.library.isNotEmpty()) {
                item { Box(Modifier.padding(horizontal = 8.dp)) { Section("Музыка на устройстве · ${remote.library.size}") } }
                itemsIndexed(remote.library) { index, track ->
                    val current = track.id == state.trackId
                    Row(
                        Modifier.fillMaxWidth().clickable { model.command("playId", id = track.id) }.padding(18.dp, 10.dp, 18.dp, 10.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Box(Modifier.width(30.dp)) {
                            if (current) Bars(state.playing) else Label("${index + 1}", 13f, color = Faint)
                        }
                        Column(Modifier.weight(1f).padding(end = 12.dp)) {
                            Label(track.title.ifEmpty { "Без названия" }, 15f, color = if (current) LocalAccent.current else Color.White)
                            if (track.artist.isNotEmpty()) Label(track.artist, 13f, color = Dim)
                        }
                        if (track.duration >= 1) Label(time(track.duration), 13f, color = Faint)
                    }
                }
            }
        } else if (remote.error == null && !remote.needCode) {
            item { Paragraph("Подключаюсь…", Modifier.padding(18.dp, 8.dp)) }
        }
    }
}

/** Что играет на устройстве: обложка и название, перемотка, кнопки и громкость — в одной карточке */
@Composable
private fun DeviceNow(model: MainViewModel, remote: Remote, state: DeviceState) =
    Column(Modifier.padding(12.dp, 6.dp).fillMaxWidth().card().padding(14.dp, 14.dp, 14.dp, 4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Cover(model.coverOf(remote.peer, state), Modifier.size(64.dp), 12.dp)
            Column(Modifier.weight(1f).padding(start = 14.dp)) {
                Label(if (state.hasTrack) state.title else "Ничего не выбрано", 17f, weight = FontWeight.Bold)
                val note = if (state.hasTrack) state.artist else "Выберите трек ниже"
                if (note.isNotEmpty()) Label(note, 13.5f, Modifier.padding(top = 2.dp), Dim)
            }
        }
        if (state.hasTrack) {
            SeekBar(
                if (state.duration > 0) (state.position / state.duration).toFloat() else 0f, "Перемотка", Modifier.padding(top = 10.dp),
            ) { model.command("seek", it * state.duration) }
            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) {
                Label(time(state.position), 12f, color = Faint)
                Label(time(state.duration), 12f, color = Faint)
            }
            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(18.dp, Alignment.CenterHorizontally), Alignment.CenterVertically) {
                IconBtn(Icons.Outlined.SkipPrevious, "Предыдущий", size = 52.dp, glyph = 32.dp, tint = Color.White) { model.command("prev") }
                RoundPlay(state.playing, 58.dp) { model.command(if (state.playing) "pause" else "play") }
                IconBtn(Icons.Outlined.SkipNext, "Следующий", size = 52.dp, glyph = 32.dp, tint = Color.White) { model.command("next") }
            }
        }
        Loudness(state.volume, Modifier.padding(top = 6.dp, bottom = 6.dp)) { model.command("volume", it) }
    }

@Composable
private fun CodeDialog(error: String?, onCode: (String) -> Unit, onDismiss: () -> Unit) {
    var code by rememberSaveable { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Label("Код устройства", 19f, weight = FontWeight.Bold) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Paragraph(error ?: "Он показан на том устройстве, где включена видимость в сети")
                Field(code, "6 цифр", keyboard = KeyboardType.NumberPassword) { code = it.filter(Char::isDigit).take(6) }
            }
        },
        confirmButton = { TextButton(onClick = { onCode(code) }, enabled = code.length == 6) { Text("Подключить") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Отмена") } },
    )
}

@Composable
fun Settings(model: MainViewModel) {
    val account by model.account.collectAsStateWithLifecycle()
    val uri = LocalUriHandler.current
    val context = LocalContext.current
    var allowed by remember { mutableStateOf(model.playersAllowed) }
    LifecycleResumeEffect(Unit) {
        allowed = model.playersAllowed
        onPauseOrDispose {}
    }
    val state = rememberLazyListState()
    LazyColumn(Modifier.fillMaxSize().soften(state), state, PaddingValues(bottom = 12.dp)) {
        item {
            if (account.signedIn) Head("Яндекс ID", account.login.ifEmpty { "Настройки" }, "Вы вошли", Icons.Outlined.Settings, DevicesColor)
            else Head("Яндекс Музыка", "Вход в Яндекс", "Плейлисты, лайки, волна и Станция", Icons.Outlined.PersonOutline, WaveColor)
        }
        item {
            val settings = model.playback.sound
            val sound by settings.state.collectAsStateWithLifecycle()
            CardBox("Звук на телефоне") {
                val route by model.playback.route.collectAsStateWithLifecycle()
                var outputs by remember { mutableStateOf<List<android.media.AudioDeviceInfo>?>(null) }
                val format = model.playback.player.audioFormat
                if (format != null) {
                    val details = listOfNotNull(format.sampleMimeType?.substringAfter('/'),
                        format.sampleRate.takeIf { it > 0 }?.let { "$it Гц" },
                        format.bitrate.takeIf { it > 0 }?.let { "${it / 1000} кбит/с" })
                    if (details.isNotEmpty()) Label(details.joinToString(" · "), 13f)
                }
                Pill("Вывод · $route", null) {
                    val audio = context.getSystemService(android.media.AudioManager::class.java)
                    outputs = if (outputs != null) null else audio.getDevices(android.media.AudioManager.GET_DEVICES_OUTPUTS).toList()
                }
                outputs?.let { devices ->
                    MenuRow("Как в Android") { model.playback.chooseOutput(null); outputs = null }
                    devices.forEach { device ->
                        MenuRow("${device.productName} · ${device.id}") { model.playback.chooseOutput(device); outputs = null }
                    }
                }
                Label(if (sound.fade == 0) "Crossfade выключен" else "Crossfade · ${sound.fade} с", 14f)
                Slider(sound.fade.toFloat(), { settings.change(sound.copy(fade = it.roundToInt())) },
                    valueRange = 0f..12f, steps = 11)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Switch(sound.level, { settings.change(sound.copy(level = it)) })
                    Label("Выравнивать громкость", 14f)
                }
                var expanded by rememberSaveable { mutableStateOf(false) }
                Pill(if (expanded) "Свернуть эквалайзер" else "Эквалайзер", null) { expanded = !expanded }
                if (expanded) {
                    val presets = listOf("Сброс" to List(5) { 0 }, "Бас" to listOf(6,4,0,0,0),
                        "Вокал" to listOf(-2,0,4,4,0), "Рок" to listOf(4,2,-2,2,4))
                    presets.chunked(2).forEach { pair ->
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            pair.forEach { (name, bands) ->
                                Pill(name, null, primary = sound.bands == bands) { settings.change(sound.copy(bands = bands)) }
                            }
                        }
                    }
                    listOf("60 Гц", "230 Гц", "910 Гц", "3,6 кГц", "12 кГц").forEachIndexed { index, label ->
                        Label("$label   ·   ${sound.bands[index]} дБ", 14f)
                        Slider(sound.bands[index].toFloat(), { value ->
                            settings.change(sound.copy(bands = sound.bands.toMutableList().apply { set(index, value.roundToInt()) }))
                        }, valueRange = -12f..12f, steps = 23)
                    }
                }
            }
        }
        item {
            CardBox("Яндекс Музыка") {
                if (account.signedIn) {
                    Pill("Выйти из аккаунта", null, onClick = model::signOut)
                } else {
                    Paragraph(
                        "Музыка играет прямо в приложении. Это неофициально и нарушает правила Яндекс Музыки: аккаунт теоретически " +
                            "могут ограничить, а Яндекс может в любой момент это сломать. Нужна подписка Плюс."
                    )
                    val link = account.link
                    if (link == null) {
                        Pill("Войти в Яндекс", Icons.Outlined.PersonOutline, primary = true, onClick = model::signIn)
                    } else {
                        Paragraph("Откройте ссылку, подтвердите вход и вернитесь сюда.", color = Color.White)
                        Pill("Подтвердить в браузере", Icons.AutoMirrored.Outlined.OpenInNew, primary = true) { runCatching { uri.openUri(link) } }
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Pill("Скопировать ссылку", null) {
                                context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Вход", link))
                            }
                            Pill("Отменить", null, onClick = model::cancelSignIn)
                        }
                    }
                    if (account.note.isNotEmpty()) Paragraph(account.note)
                }
            }
        }
        item {
            CardBox("Spotify, YouTube Music и другие плееры") {
                Paragraph(
                    if (allowed) "Доступ есть. Включите музыку в другом плеере и выберите его в «Где играет»."
                    else "Resonance может управлять другими плеерами телефона. Android требует для этого доступ к уведомлениям; сами уведомления приложение не читает."
                )
                Pill(if (allowed) "Изменить доступ" else "Дать доступ", null) {
                    context.startActivity(Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                }
            }
        }
        item {
            CardBox("Виджет") {
                Paragraph("Обложка, название и кнопки прямо на рабочем столе.")
                Pill("Добавить на рабочий стол", null) {
                    val widgets = context.getSystemService(AppWidgetManager::class.java)
                    val asked = widgets.isRequestPinAppWidgetSupported &&
                        widgets.requestPinAppWidget(ComponentName(context, PlayerWidget::class.java), null, null)
                    if (!asked) model.messages.value = "Удерживайте пустое место рабочего стола → «Виджеты»"
                }
            }
        }
    }
}
