package com.resonance.player.ym

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import com.resonance.player.data.Song
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.CookieManager
import java.net.HttpURLConnection
import java.net.URI
import java.net.URL
import java.net.URLEncoder
import java.security.KeyStore
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.ConcurrentHashMap
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

data class YmList(val kind: String, val title: String, val count: Int, val cover: String)
data class Wave(val id: String, val title: String, val color: String, val image: String)
data class WaveGroup(val title: String, val items: List<Wave>)
data class WaveBatch(val batch: String, val songs: List<Song>)

const val MY_WAVE = "user:onyourwave"
const val LIKED_KIND = "3"

class NotSignedIn : IOException("Войдите в Яндекс")

/** Начатый вход: ссылку открывают в браузере и подтверждают, мы ждём */
class LoginSession(val link: String, internal val cookies: CookieManager, internal val csrf: String, internal val submit: String)

/**
 * Яндекс Музыка — те же запросы, что в плеере на ПК (src/Station.cs, src/player/Catalog.cs).
 * Неофициально: нарушает правила Яндекс Музыки, и Яндекс может это в любой момент сломать.
 * Все методы блокирующие.
 */
class Yandex(context: Context) {
    private val tokenFile = File(context.filesDir, "yandex.dat")
    @Volatile private var xToken: String? = null
    @Volatile private var musicToken: String? = null
    @Volatile var login: String = ""
        private set
    @Volatile private var uid: String? = null
    private val streams = ConcurrentHashMap<String, Pair<String, Long>>()

    val signedIn get() = xToken != null

    init {
        runCatching {
            val o = JSONObject(decrypt(tokenFile.readText()))
            xToken = o.getString("x")
            musicToken = o.optString("m").ifEmpty { null }
            login = o.optString("login")
        }
    }

    // ---------- вход ----------

    fun startLogin(): LoginSession {
        val cookies = CookieManager()
        val html = http("GET", PASSPORT, cookies = cookies).body
        val csrf = Regex("__CSRF__ = \"([^\"]+)").find(html)?.groupValues?.get(1)
            ?: throw IOException("Страница входа Яндекса изменилась")
        val headers = mapOf("X-CSRF-Token" to csrf)
        val submit = http(
            "POST", "$PASSPORT/api/passport/auth/password/submit", "{\"retpath\":\"https://passport.yandex.ru/\"}",
            "application/json", headers, cookies,
        ).body
        val track = JSONObject(submit).optString("track_id").ifEmpty { throw IOException("Вход недоступен") }
        val code = http(
            "POST", "$PASSPORT/api/passport/auth/magic/code", "location_id=0&magic_track_id=${enc(track)}&track_id=",
            FORM, headers, cookies,
        ).body
        val link = JSONObject(code).optString("link")
        if (!link.startsWith("https://")) throw IOException("Яндекс не выдал код входа")
        return LoginSession(link, cookies, csrf, submit)
    }

    /** true — вход подтверждён и сохранён */
    fun checkLogin(session: LoginSession): Boolean {
        val headers = mapOf("X-CSRF-Token" to session.csrf)
        val status = JSONObject(
            http("POST", "$PASSPORT/api/passport/auth/magic/code/status", session.submit, "application/json", headers, session.cookies).body
        )
        if (status.optString("state") != "otp_auth_finished") return false
        http(
            "POST", "$PASSPORT/api/passport/sessions/get_session", "track_id=${enc(status.optString("trackId"))}",
            FORM, headers, session.cookies,
        )
        val cookie = session.cookies.cookieStore.get(URI("https://passport.yandex.ru/")).joinToString("; ") { "${it.name}=${it.value}" }
        val answer = http(
            "POST", "https://mobileproxy.passport.yandex.net/1/bundle/oauth/token_by_sessionid",
            "client_id=c0ebe342af7d48fbbbfcf2d2eedb8f9e&client_secret=ad0a908f0aa341a182a37ecd75bc319e", FORM,
            mapOf("Ya-Client-Host" to "passport.yandex.ru", "Ya-Client-Cookie" to cookie),
        )
        val x = JSONObject(answer.body).optString("access_token").ifEmpty { throw IOException("Яндекс не выдал токен") }
        val name = runCatching {
            JSONObject(
                http(
                    "GET", "https://mobileproxy.passport.yandex.net/1/bundle/account/short_info/?avatar_size=islands-300",
                    headers = mapOf("Authorization" to "OAuth $x"),
                ).body
            ).optString("display_login")
        }.getOrDefault("")
        val music = musicToken(x)
        xToken = x
        musicToken = music
        login = name
        uid = null
        save()
        return true
    }

    fun logout() {
        xToken = null
        musicToken = null
        login = ""
        uid = null
        streams.clear()
        tokenFile.delete()
    }

    private fun musicToken(x: String): String {
        val answer = http(
            "POST", "https://oauth.mobile.yandex.net/1/token",
            "client_secret=53bc75238f0c4d08a118e51fe9203300&client_id=23cabbbdc6cd418abb4b39c32c41195d&grant_type=x-token&access_token=${enc(x)}",
            FORM,
        )
        val token = runCatching { JSONObject(answer.body).optString("access_token") }.getOrDefault("")
        if (token.isNotEmpty()) return token
        if (answer.status in listOf(400, 401, 403)) throw NotSignedIn()
        throw IOException("Яндекс недоступен (${answer.status})")
    }

    /** path — у Яндекс Музыки или полный адрес другого API Яндекса (колонки) */
    internal fun api(path: String, form: String? = null, type: String = FORM): JSONObject {
        repeat(2) {
            val x = xToken ?: throw NotSignedIn()
            val token = musicToken ?: musicToken(x).also { musicToken = it; save() }
            val answer = http(
                if (form == null) "GET" else "POST", if (path.startsWith("https://")) path else MUSIC + path, form, type,
                mapOf("Authorization" to "OAuth $token", "X-Yandex-Music-Client" to "YandexMusicAndroid/24023621"),
            )
            when (answer.status) {
                200 -> return JSONObject(answer.body)
                401, 403 -> musicToken = null
                else -> throw IOException("Яндекс ответил ${answer.status}")
            }
        }
        throw NotSignedIn()
    }

    fun uid(): String = uid ?: api("/account/status").getJSONObject("result").getJSONObject("account")
        .optString("uid").ifEmpty { throw IOException("Нет аккаунта Яндекс Музыки") }.also { uid = it }

    // ---------- каталог ----------

    /** Свои плейлисты; «Мне нравится» показывается отдельно */
    fun lists(): List<YmList> = api("/users/${uid()}/playlists/list").getJSONArray("result").objects()
        .map {
            val cover = it.optJSONObject("cover")
            val uri = cover?.optString("uri").orEmpty().ifEmpty { cover?.optJSONArray("itemsUri")?.optString(0).orEmpty() }
                .ifEmpty { it.optString("ogImage") }
            YmList(it.optString("kind"), it.optString("title"), it.optInt("trackCount"), uri)
        }
        .filter { DIGITS.matches(it.kind) && it.kind != LIKED_KIND }

    fun playlist(kind: String): List<Song> {
        require(DIGITS.matches(kind))
        return songs(api("/users/${uid()}/playlists/$kind").getJSONObject("result").optJSONArray("tracks"), kind == LIKED_KIND)
    }

    fun track(id: String): Song? {
        require(trackId(id))
        return api("/tracks", "track-ids=$id").getJSONArray("result").objects().firstOrNull()?.let(::song)
    }

    fun search(text: String): List<Song> =
        api("/search?type=track&page=0&text=${enc(text)}").optJSONObject("result")?.optJSONObject("tracks")
            ?.optJSONArray("results")?.objects()?.map(::song).orEmpty()

    /* целые треки, обёртки {track} или только номера — их подробности берём пачками */
    private fun songs(tracks: JSONArray?, onlyAvailable: Boolean = false): List<Song> {
        val slots = mutableListOf<Pair<String, JSONObject?>>()
        tracks?.objects()?.forEach { item ->
            val track = item.optJSONObject("track") ?: item.takeIf { it.has("title") }
            val id = (track ?: item).optString("id").substringBefore(':')
            if (trackId(id)) slots += id to track
        }
        val resolved = mutableMapOf<String, JSONObject>()
        slots.filter { it.second == null }.map { it.first }.distinct().chunked(200).forEach { part ->
            api("/tracks", "track-ids=${enc(part.joinToString(","))}").getJSONArray("result").objects()
                .associateByTo(resolved) { it.optString("id") }
        }
        return slots.mapNotNull { (id, track) ->
            (track ?: resolved[id])?.takeIf { !onlyAvailable || available(it) }?.let(::song)
        }
    }

    // ---------- волны ----------

    fun waveGroups(): List<WaveGroup> = api("/landing-blocks/waves").let { it.optJSONObject("result") ?: it }
        .optJSONArray("waves")?.objects()?.mapNotNull { group ->
            val items = group.optJSONArray("items")?.objects()
                ?.map {
                    Wave(
                        it.optString("stationId"), it.optString("title"),
                        it.optJSONObject("colors")?.optString("average").orEmpty(), it.optString("compactImageUrl"),
                    )
                }
                ?.filter { isWave(it.id) }.orEmpty()
            if (items.isEmpty()) null else WaveGroup(group.optString("title"), items)
        }.orEmpty()

    /** Следующая пачка волны; after — последний сыгранный, чтобы поток шёл дальше */
    fun waveTracks(station: String, after: String = ""): WaveBatch {
        require(isWave(station))
        val queue = if (DIGITS.matches(after)) "&queue=$after" else ""
        val result = api("/rotor/station/$station/tracks?settings2=true$queue").getJSONObject("result")
        val songs = result.optJSONArray("sequence")?.objects()?.mapNotNull { it.optJSONObject("track")?.let(::song) }.orEmpty()
        return WaveBatch(result.optString("batchId"), songs)
    }

    /** Волна учится на том, что слушают: radioStarted, trackStarted, trackFinished, skip */
    fun waveFeedback(station: String, batch: String, type: String, song: Song?, playedSeconds: Double) {
        if (!isWave(station) || !Regex("[A-Za-z0-9._-]{0,80}").matches(batch)) return
        val format = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }
        val body = JSONObject().put("type", type).put("timestamp", format.format(Date())).put("from", "resonance-player")
        if (song != null && song.isYandex) {
            body.put("trackId", song.ymId + if (DIGITS.matches(song.albumId)) ":${song.albumId}" else "")
            if (type != "trackStarted") body.put("totalPlayedSeconds", playedSeconds.coerceAtLeast(0.0))
        }
        val query = if (batch.isNotEmpty()) "?batch-id=$batch" else ""
        api("/rotor/station/$station/feedback$query", body.toString(), "application/json")
    }

    // ---------- лайки и ссылки ----------

    /** kind: likes или dislikes */
    fun rated(kind: String): Set<String> = api("/users/${uid()}/$kind/tracks").getJSONObject("result")
        .getJSONObject("library").getJSONArray("tracks").objects().map { it.optString("id") }.toSet()

    fun rate(id: String, kind: String, on: Boolean) {
        require(DIGITS.matches(id))
        api("/users/${uid()}/$kind/tracks/${if (on) "add-multiple" else "remove"}", "track-ids=$id")
    }

    // ---------- сам файл трека ----------

    /** Прямая ссылка на mp3. Нужна подписка Плюс; отрывки и зашифрованное не берём. Ссылка живёт недолго. */
    fun streamUrl(id: String): String {
        require(trackId(id))
        streams[id]?.let { (url, at) -> if (System.currentTimeMillis() - at < 60_000) return url }
        val infos = api("/tracks/$id/download-info").getJSONArray("result").objects()
        val best = infos.filter { it.optString("codec") == "mp3" && !it.optBoolean("preview") }
            .maxByOrNull { it.optInt("bitrateInKbps") }
            ?: throw IOException("Яндекс не дал трек — нужна подписка Плюс")
        val info = best.optString("downloadInfoUrl")
        if (!Regex("https://[a-z0-9.-]+\\.yandex\\.(net|ru)/.*").matches(info)) throw IOException("Чужой адрес трека")
        val url = directUrl(http("GET", info).body) ?: throw IOException("Яндекс не дал трек")
        streams[id] = url to System.currentTimeMillis()
        return url
    }

    /** Скачать mp3 в файл. Переадресации идём сами и только по https на адреса Яндекса. */
    fun download(id: String, to: File) {
        var url = streamUrl(id)
        repeat(5) {
            val c = URL(url).openConnection() as HttpURLConnection
            c.instanceFollowRedirects = false
            c.connectTimeout = 20_000
            c.readTimeout = 20_000
            try {
                val status = c.responseCode
                if (status in 300..399) {
                    val next = URL(URL(url), c.getHeaderField("Location") ?: "")
                    if (next.protocol != "https" || !Regex("(.*\\.)?yandex\\.(net|ru)").matches(next.host)) {
                        throw IOException("Трек переадресовали на чужой адрес")
                    }
                    url = next.toString()
                } else {
                    if (status != 200) throw IOException("Сервер ответил $status")
                    to.parentFile?.mkdirs()
                    val part = File(to.path + ".part")
                    c.inputStream.use { input -> part.outputStream().use { input.copyTo(it) } }
                    if (!part.renameTo(to)) throw IOException("Не удалось сохранить файл")
                    return
                }
            } finally {
                c.disconnect()
            }
        }
        throw IOException("Слишком много переадресаций")
    }

    // ---------- сеть и хранение ----------

    private class Answer(val status: Int, val body: String)

    /* куки ведём сами: у каждого входа свои, и переадресации идём по одной, чтобы их не потерять */
    private fun http(
        method: String, url: String, body: String? = null, type: String = FORM,
        headers: Map<String, String> = emptyMap(), cookies: CookieManager? = null,
    ): Answer {
        var address = url
        var verb = method
        var send = body
        repeat(6) {
            val c = URL(address).openConnection() as HttpURLConnection
            try {
                c.instanceFollowRedirects = false
                c.connectTimeout = 12_000
                c.readTimeout = 12_000
                c.requestMethod = verb
                c.setRequestProperty("User-Agent", "Mozilla/5.0 (Linux; Android) Resonance/1")
                c.setRequestProperty("Accept", "application/json, text/html, */*")
                headers.forEach { (k, v) -> c.setRequestProperty(k, v) }
                cookies?.get(URI(address), emptyMap())?.forEach { (k, v) ->
                    if (v.isNotEmpty()) c.setRequestProperty(k, v.joinToString("; "))
                }
                if (send != null) {
                    c.doOutput = true
                    c.setRequestProperty("Content-Type", type)
                    c.outputStream.use { it.write(send!!.toByteArray()) }
                }
                val status = c.responseCode
                cookies?.put(URI(address), c.headerFields.filterKeys { it != null })
                val location = c.getHeaderField("Location")
                if (cookies != null && status in listOf(301, 302, 303) && location != null) {
                    address = URL(URL(address), location).toString()
                    if (!address.startsWith("https://")) throw IOException("Небезопасная переадресация")
                    verb = "GET"
                    send = null
                } else {
                    val stream = if (status >= 400) c.errorStream else c.inputStream
                    return Answer(status, stream?.bufferedReader()?.use { it.readText() }.orEmpty())
                }
            } finally {
                c.disconnect()
            }
        }
        throw IOException("Слишком много переадресаций")
    }

    private fun save() {
        val x = xToken ?: return
        runCatching {
            tokenFile.writeText(encrypt(JSONObject().put("x", x).put("m", musicToken ?: "").put("login", login).toString()))
        }
    }

    /* токен лежит зашифрованным ключом из Android Keystore */
    private fun key(): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(KEY, null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
            init(
                KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .build()
            )
            generateKey()
        }
    }

    private fun encrypt(text: String): String {
        val cipher = Cipher.getInstance(TRANSFORM).apply { init(Cipher.ENCRYPT_MODE, key()) }
        return Base64.encodeToString(cipher.iv + cipher.doFinal(text.toByteArray()), Base64.NO_WRAP)
    }

    private fun decrypt(text: String): String {
        val bytes = Base64.decode(text, Base64.NO_WRAP)
        val cipher = Cipher.getInstance(TRANSFORM).apply { init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes, 0, 12)) }
        return String(cipher.doFinal(bytes, 12, bytes.size - 12))
    }

    companion object {
        private const val PASSPORT = "https://passport.yandex.ru/pwl-yandex"
        private const val MUSIC = "https://api.music.yandex.net"
        private const val FORM = "application/x-www-form-urlencoded"
        private const val KEY = "yandex"
        private const val TRANSFORM = "AES/GCM/NoPadding"
        private const val SALT = "XGRlBW9FXlekgbPrRHuSiA"
        private val upload = Regex("[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")
        fun trackId(id: String) = DIGITS.matches(id) || upload.matches(id)
        fun available(t: JSONObject) = trackId(t.optString("id")) && t.optBoolean("available", true) &&
            !t.optBoolean("deleted") && t.optString("state") != "blocked"
        private val DIGITS = Regex("[0-9]{1,12}")

        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")

        fun isWave(id: String) = Regex("[a-z][a-z-]{0,30}:[A-Za-z0-9_.-]{1,60}").matches(id)

        /** Из XML с адресом файла и подписью — готовая ссылка на mp3 */
        fun directUrl(xml: String): String? {
            fun tag(name: String) = Regex("<$name>([^<]*)</$name>").find(xml)?.groupValues?.get(1).orEmpty()
            val host = tag("host")
            val path = tag("path")
            val ts = tag("ts")
            if (!Regex("[a-z0-9.-]+\\.yandex\\.(net|ru)").matches(host) || !path.startsWith("/") || ts.isEmpty()) return null
            val sign = MessageDigest.getInstance("MD5").digest((SALT + path.substring(1) + tag("s")).toByteArray())
                .joinToString("") { "%02x".format(it) }
            return "https://$host/get-mp3/$sign/$ts$path"
        }

        fun song(t: JSONObject): Song {
            val version = t.optString("version")
            val artists = t.optJSONArray("artists")?.objects()?.joinToString(", ") { it.optString("name") }.orEmpty()
            val album = t.optJSONArray("albums")?.optJSONObject(0)
            return Song.yandex(
                t.optString("id"), t.optString("title").ifEmpty { t.optString("filename") } + if (version.isEmpty()) "" else " ($version)", artists.ifBlank { t.optString("ugcArtistName") },
                album?.optString("title").orEmpty(), t.optDouble("durationMs", 0.0) / 1000, t.optString("coverUri"),
                album?.optString("id").orEmpty(),
            )
        }

        private fun JSONArray.objects(): List<JSONObject> = (0 until length()).mapNotNull { optJSONObject(it) }
    }
}
