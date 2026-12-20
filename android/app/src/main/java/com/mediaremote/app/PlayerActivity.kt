package com.mediaremote.app

import android.app.Activity
import android.app.Dialog
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.Tracks
import androidx.media3.common.VideoSize
import androidx.media3.common.text.CueGroup
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector
import androidx.media3.exoplayer.upstream.DefaultLoadErrorHandlingPolicy
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.util.Locale
import java.util.concurrent.Executors

@OptIn(UnstableApi::class)
@Suppress("UnsafeOptInUsageError")
class PlayerActivity : Activity(), Player.Listener {

    companion object {
        const val EXTRA_ITEM_ID = "itemId"
        const val EXTRA_QUEUE_IDS = "queueItemIds"
        const val EXTRA_TITLE = "title"
        private const val PROGRESS_INTERVAL_MS = 10_000L
        private const val CONTROLS_HIDE_DELAY_MS = 3_500L
    }

    private data class EmbyMediaStream(
        val index: Int,
        val type: String,
        val codec: String,
        val language: String,
        val displayTitle: String,
        val isExternal: Boolean,
        val isDefault: Boolean,
        val width: Int?,
        val height: Int?,
        val deliveryUrl: String
    )

    private data class EmbyChapter(val startTicks: Long, val name: String)

    private data class EmbySource(
        val id: String,
        val container: String,
        val directStreamUrl: String,
        val transcodingUrl: String,
        val supportsDirectPlay: Boolean,
        val supportsDirectStream: Boolean,
        val supportsTranscoding: Boolean,
        val defaultAudioIndex: Int?,
        val defaultSubtitleIndex: Int?,
        val runTimeTicks: Long,
        val streams: List<EmbyMediaStream>,
        val chapters: List<EmbyChapter>
    )

    private data class EmbyItemDetails(
        val id: String,
        val name: String,
        val type: String,
        val seriesId: String,
        val seriesName: String,
        val seasonId: String,
        val parentIndexNumber: Int?,
        val indexNumber: Int?,
        val productionYear: Int?,
        val runTimeTicks: Long,
        val playbackPositionTicks: Long,
        val mediaSources: List<EmbySource>,
        val chapters: List<EmbyChapter>,
        val streams: List<EmbyMediaStream>
    )

    private data class ResolvedPlayback(
        val url: String,
        val mimeType: String?,
        val mediaSourceId: String,
        val playMethod: String,
        val isTranscode: Boolean,
        val source: EmbySource
    )

    private data class CueTransition(val positionMs: Long, val text: String, val bitmap: Bitmap?)

    private lateinit var session: EmbySession
    private lateinit var embyStore: EmbySessionStore
    private lateinit var authClient: EmbyAuthClient
    private lateinit var trackSelector: DefaultTrackSelector
    private lateinit var player: ExoPlayer

    private lateinit var playerView: PlayerView
    private lateinit var controlsRoot: View
    private lateinit var topBar: View
    private lateinit var bottomPanel: View
    private lateinit var subtitleContainer: View
    private lateinit var subtitleText: TextView
    private lateinit var subtitleImage: ImageView
    private lateinit var bufferingSpinner: ProgressBar
    private lateinit var errorOverlay: View
    private lateinit var errorTitle: TextView
    private lateinit var errorText: TextView
    private lateinit var playPauseBtn: ImageView
    private lateinit var titleText: TextView
    private lateinit var playerSubtitleText: TextView
    private lateinit var seekBar: SeekBar
    private lateinit var currentTimeText: TextView
    private lateinit var durationText: TextView
    private lateinit var chapterPrevBtn: ImageView
    private lateinit var chapterNextBtn: ImageView
    private lateinit var chapterText: TextView
    private lateinit var muteBtn: ImageView
    private lateinit var volumeSeekBar: SeekBar
    private lateinit var prevBtn: ImageView
    private lateinit var nextBtn: ImageView
    private lateinit var fullscreenBtn: ImageView
    private lateinit var speedBtn: TextView
    private lateinit var displayModeBtn: ImageView
    private lateinit var errorRetryBtn: View
    private lateinit var errorCloseBtn: View
    private lateinit var backBtn: View
    private lateinit var rotateBtn: View
    private lateinit var rewindBtn: View
    private lateinit var forwardBtn: View
    private lateinit var audioBtn: View
    private lateinit var subtitleBtn: View

    private val mainHandler = Handler(Looper.getMainLooper())
    private val ioExecutor = Executors.newSingleThreadExecutor()
    private val reportExecutor = Executors.newSingleThreadExecutor()

    private var itemId: String = ""
    private var queueItemIds = mutableListOf<String>()
    private var episodeQueue = mutableListOf<String>()
    private var currentItem: EmbyItemDetails? = null
    private var currentSource: EmbySource? = null
    private var currentPlayback: ResolvedPlayback? = null
    private var playSessionId = ""
    private var chapters: List<EmbyChapter> = emptyList()
    private var currentChapterIndex = -1
    private var selectedAudioStreamIndex: Int? = null
    private var selectedSubtitleStreamIndex: Int? = null
    private var subtitleOffsetMs = 0L
    private var currentSpeed = 1f
    private var muted = false
    private var lastNonZeroVolume = 1f
    private var lastKnownPositionMs = 0L
    private var lastProgressReportAt = 0L
    private var lastReportedPositionMs = 0L
    private var isPrepared = false
    private var isBuffering = false
    private var isSeeking = false
    private var controlsVisible = true
    private var isImmersive = true
    private var originalRequestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
    private var displayModeIndex = 0
    private var currentDialog: Dialog? = null
    private var subtitleOffsetValueView: TextView? = null
    private var suppressNextCueClear = false
    private val subtitleTransitions = mutableListOf<CueTransition>()
    private var currentSubtitleText = ""
    private var currentSubtitleBitmap: Bitmap? = null

    private val progressTicker = object : Runnable {
        override fun run() {
            if (isFinishing || isDestroyed) return
            updateProgressUi()
            mainHandler.postDelayed(this, 100)
        }
    }

    private val hideControlsRunnable = Runnable {
        if (player.isPlaying && !isSeeking && controlsVisible) hideControls()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        originalRequestedOrientation = requestedOrientation
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        embyStore = EmbySessionStore(applicationContext)
        val loaded = embyStore.load()
        if (loaded == null) {
            Toast.makeText(this, "Sign in to your Emby account first.", Toast.LENGTH_LONG).show()
            finish()
            return
        }
        session = loaded
        authClient = EmbyAuthClient(applicationContext, deviceName())
        setContentView(R.layout.activity_player)
        bindViews()
        itemId = intent.getStringExtra(EXTRA_ITEM_ID).orEmpty()
        if (itemId.isBlank()) {
            Toast.makeText(this, "No media item selected.", Toast.LENGTH_SHORT).show()
            finish()
            return
        }
        queueItemIds = parseQueueIds(intent.getStringExtra(EXTRA_QUEUE_IDS))
        setupPlayer()
        setupControls()
        setupInsets()
        applyImmersive(true)
        loadItem(itemId, null)
        mainHandler.post(progressTicker)
    }

    private fun bindViews() {
        playerView = findViewById(R.id.playerView)
        controlsRoot = findViewById(R.id.controlsRoot)
        topBar = findViewById(R.id.topBar)
        bottomPanel = findViewById(R.id.bottomPanel)
        subtitleContainer = findViewById(R.id.subtitleContainer)
        subtitleText = findViewById(R.id.subtitleText)
        subtitleImage = findViewById(R.id.subtitleImage)
        bufferingSpinner = findViewById(R.id.bufferingSpinner)
        errorOverlay = findViewById(R.id.errorOverlay)
        errorTitle = findViewById(R.id.errorTitle)
        errorText = findViewById(R.id.errorText)
        playPauseBtn = findViewById(R.id.playPauseBtn)
        titleText = findViewById(R.id.titleText)
        playerSubtitleText = findViewById(R.id.playerSubtitleText)
        seekBar = findViewById(R.id.seekBar)
        currentTimeText = findViewById(R.id.currentTimeText)
        durationText = findViewById(R.id.durationText)
        chapterPrevBtn = findViewById(R.id.chapterPrevBtn)
        chapterNextBtn = findViewById(R.id.chapterNextBtn)
        chapterText = findViewById(R.id.chapterText)
        muteBtn = findViewById(R.id.muteBtn)
        volumeSeekBar = findViewById(R.id.volumeSeekBar)
        prevBtn = findViewById(R.id.prevBtn)
        nextBtn = findViewById(R.id.nextBtn)
        fullscreenBtn = findViewById(R.id.fullscreenBtn)
        speedBtn = findViewById(R.id.speedBtn)
        displayModeBtn = findViewById(R.id.displayModeBtn)
        errorRetryBtn = findViewById(R.id.errorRetryBtn)
        errorCloseBtn = findViewById(R.id.errorCloseBtn)
        backBtn = findViewById(R.id.backBtn)
        rotateBtn = findViewById(R.id.rotateBtn)
        rewindBtn = findViewById(R.id.rewindBtn)
        forwardBtn = findViewById(R.id.forwardBtn)
        audioBtn = findViewById(R.id.audioBtn)
        subtitleBtn = findViewById(R.id.subtitleBtn)
    }

    private fun setupPlayer() {
        trackSelector = DefaultTrackSelector(this)
        val headers = mapOf(
            "X-Emby-Token" to session.accessToken,
            "Accept" to "*/*",
            "User-Agent" to "Emby External Launcher/1.0.0 (Android Media3)"
        )
        val httpFactory = DefaultHttpDataSource.Factory()
            .setDefaultRequestProperties(headers)
            .setConnectTimeoutMs(9_000)
            .setReadTimeoutMs(18_000)
            .setAllowCrossProtocolRedirects(true)
        val mediaSourceFactory = DefaultMediaSourceFactory(httpFactory)
            .setLoadErrorHandlingPolicy(DefaultLoadErrorHandlingPolicy(6))
        val audioAttributes = AudioAttributes.Builder()
            .setUsage(C.USAGE_MEDIA)
            .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
            .build()
        player = ExoPlayer.Builder(this)
            .setTrackSelector(trackSelector)
            .setMediaSourceFactory(mediaSourceFactory)
            .setSeekBackIncrementMs(10_000)
            .setSeekForwardIncrementMs(10_000)
            .setHandleAudioBecomingNoisy(true)
            .setAudioAttributes(audioAttributes, true)
            .setWakeMode(C.WAKE_MODE_NETWORK)
            .build()
        player.addListener(this)
        playerView.player = player
        playerView.setUseController(false)
        playerView.setKeepContentOnPlayerReset(true)
        playerView.resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
        try { playerView.getSubtitleView()?.visibility = View.GONE } catch (_: Exception) { }
        player.volume = 1f
        volumeSeekBar.progress = 100
    }

    private fun setupControls() {
        backBtn.setOnClickListener { finish() }
        errorCloseBtn.setOnClickListener { finish() }
        errorRetryBtn.setOnClickListener { retryPlayback() }
        playPauseBtn.setOnClickListener { togglePlayPause() }
        findViewById<View>(R.id.playPauseWrap).setOnClickListener { togglePlayPause() }
        rewindBtn.setOnClickListener { userAction { seekBy(-10_000L) } }
        forwardBtn.setOnClickListener { userAction { seekBy(10_000L) } }
        prevBtn.setOnClickListener { userAction { playAdjacent(-1) } }
        nextBtn.setOnClickListener { userAction { playAdjacent(1) } }
        rotateBtn.setOnClickListener { userAction { toggleRotation() } }
        fullscreenBtn.setOnClickListener { userAction { toggleFullscreen() } }
        chapterPrevBtn.setOnClickListener { userAction { seekChapter(-1) } }
        chapterNextBtn.setOnClickListener { userAction { seekChapter(1) } }
        muteBtn.setOnClickListener { userAction { toggleMute() } }
        audioBtn.setOnClickListener { userAction { showAudioTracksDialog() } }
        subtitleBtn.setOnClickListener { userAction { showSubtitleDialog() } }
        speedBtn.setOnClickListener { userAction { showSpeedDialog() } }
        displayModeBtn.setOnClickListener { userAction { cycleDisplayMode() } }
        playerView.setOnClickListener { toggleControls() }
        controlsRoot.setOnClickListener { toggleControls() }

        volumeSeekBar.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                if (!fromUser) return
                val volume = progress.coerceIn(0, 100) / 100f
                muted = volume <= 0f
                if (!muted) lastNonZeroVolume = volume
                player.volume = if (muted) 0f else volume
                updateVolumeIcon()
                scheduleHideControls()
            }

            override fun onStartTrackingTouch(seekBar: SeekBar?) {
                mainHandler.removeCallbacks(hideControlsRunnable)
            }

            override fun onStopTrackingTouch(seekBar: SeekBar?) {
                reportProgress("VolumeChange", player.isPlaying.not())
                scheduleHideControls()
            }
        })

        seekBar.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                if (!fromUser || !isSeeking) return
                val duration = player.duration
                if (duration > 0) {
                    currentTimeText.text = formatTime((duration * progress / 1000L).coerceAtLeast(0))
                }
            }

            override fun onStartTrackingTouch(seekBar: SeekBar?) {
                isSeeking = true
                mainHandler.removeCallbacks(hideControlsRunnable)
            }

            override fun onStopTrackingTouch(seekBar: SeekBar?) {
                val duration = player.duration
                if (duration > 0) {
                    val target = (duration * (seekBar?.progress ?: 0) / 1000L).coerceAtLeast(0)
                    player.seekTo(target)
                    lastKnownPositionMs = target
                    subtitleTransitions.clear()
                    updateSubtitleOverlay()
                    reportProgress("Seek", player.isPlaying.not())
                }
                isSeeking = false
                scheduleHideControls()
            }
        })
        updateVolumeIcon()
        updatePlayPauseIcon()
        updateAdjacentButtons()
        updateChapterUi()
    }

    private fun setupInsets() {
        val root = findViewById<View>(R.id.playerRoot)
        root.setOnApplyWindowInsetsListener { _, insets ->
            val top: Int
            val bottom: Int
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val bars = insets.getInsets(WindowInsets.Type.systemBars())
                top = bars.top
                bottom = bars.bottom
            } else {
                @Suppress("DEPRECATION")
                top = insets.systemWindowInsetTop
                @Suppress("DEPRECATION")
                bottom = insets.systemWindowInsetBottom
            }
            topBar.setPadding(dp(14), dp(10) + top, dp(14), dp(8))
            val params = bottomPanel.layoutParams as FrameLayout.LayoutParams
            params.bottomMargin = dp(10) + bottom
            bottomPanel.layoutParams = params
            val subParams = subtitleContainer.layoutParams as FrameLayout.LayoutParams
            subParams.bottomMargin = dp(if (controlsVisible) 112 else 34) + bottom
            subtitleContainer.layoutParams = subParams
            insets
        }
    }

    // ------------------------------------------------------------------ loading

    private fun loadItem(id: String, startPositionMs: Long?) {
        itemId = id
        isPrepared = false
        showLoading(true)
        hideError()
        updateAdjacentButtons()
        ioExecutor.execute {
            try {
                val details = fetchItemDetails(id)
                val playbackInfo = fetchPlaybackInfo(id, details)
                val source = playbackInfo.second.firstOrNull() ?: details.mediaSources.firstOrNull()
                    ?: throw IllegalStateException("No playable media source was found for this item.")
                val resolved = resolvePlayback(details, source) ?: throw IllegalStateException(
                    "This item has no supported direct stream or transcode source."
                )
                val sessionId = playbackInfo.first
                val episodes = loadEpisodeQueue(details)
                mainHandler.post {
                    if (isFinishing || isDestroyed) return@post
                    preparePlayback(details, source, resolved, sessionId, startPositionMs, episodes)
                }
            } catch (e: Exception) {
                mainHandler.post {
                    if (isFinishing || isDestroyed) return@post
                    showLoading(false)
                    showError(friendlyLoadError(e), true)
                }
            }
        }
    }

    private fun preparePlayback(
        details: EmbyItemDetails,
        source: EmbySource,
        resolved: ResolvedPlayback,
        sessionId: String,
        startPositionMs: Long?,
        episodes: List<String>
    ) {
        currentItem = details
        currentSource = source
        currentPlayback = resolved
        playSessionId = sessionId
        episodeQueue = episodes.toMutableList()
        if (episodeQueue.isEmpty() && queueItemIds.isNotEmpty()) episodeQueue = queueItemIds.toMutableList()
        val resumeTicks = details.playbackPositionTicks
        val resumeMs = startPositionMs ?: (resumeTicks / 10_000L).coerceAtLeast(0L)
        lastKnownPositionMs = resumeMs
        lastReportedPositionMs = resumeMs
        chapters = if (details.chapters.isNotEmpty()) details.chapters else source.chapters
        currentChapterIndex = -1
        subtitleTransitions.clear()
        currentSubtitleText = ""
        currentSubtitleBitmap = null
        updateSubtitleOverlay()
        selectedAudioStreamIndex = source.defaultAudioIndex
        selectedSubtitleStreamIndex = source.defaultSubtitleIndex
        titleText.text = details.name
        playerSubtitleText.text = subtitleLine(details)

        val subtitleConfigs = buildSubtitleConfigurations(details, source)
        val mediaItemBuilder = MediaItem.Builder()
            .setUri(Uri.parse(resolved.url))
            .setMediaId(details.id)
            .setMediaMetadata(
                MediaMetadata.Builder()
                    .setTitle(details.name)
                    .setSubtitle(subtitleLine(details))
                    .build()
            )
            .setSubtitleConfigurations(subtitleConfigs)
        if (!resolved.mimeType.isNullOrBlank()) mediaItemBuilder.setMimeType(resolved.mimeType)
        val mediaItem = mediaItemBuilder.build()

        player.stop()
        player.clearMediaItems()
        player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
            .clearOverridesOfType(C.TRACK_TYPE_AUDIO)
            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
            .build()
        player.setMediaItem(mediaItem, resumeMs)
        player.playWhenReady = true
        player.prepare()
        isPrepared = true
        lastProgressReportAt = System.currentTimeMillis()
        reportPlaybackStart(resumeMs, paused = false)
        updateChapterUi()
        updateAdjacentButtons()
        showControls()
    }

    private fun fetchItemDetails(id: String): EmbyItemDetails {
        val fields = "MediaSources,MediaStreams,Chapters,Overview,SeriesId,SeasonId,ParentIndexNumber,IndexNumber,UserData,RunTimeTicks,ProductionYear"
        val json = embyJson(
            "GET",
            "/Users/${encode(session.userId)}/Items/${encode(id)}?Fields=${encode(fields)}",
            null
        ) ?: throw IllegalStateException("The Emby server did not return item details.")
        val sources = parseSources(json.optJSONArray("MediaSources"))
        val streams = sources.firstOrNull()?.streams ?: parseStreams(json.optJSONArray("MediaStreams"))
        val chapters = parseChapters(json.optJSONArray("Chapters")).ifEmpty {
            sources.firstOrNull()?.chapters ?: emptyList()
        }
        val userData = json.optJSONObject("UserData")
        return EmbyItemDetails(
            id = json.optString("Id").ifBlank { id },
            name = json.optString("Name").ifBlank { "Video" },
            type = json.optString("Type"),
            seriesId = json.optString("SeriesId"),
            seriesName = json.optString("SeriesName"),
            seasonId = json.optString("SeasonId"),
            parentIndexNumber = json.optInt("ParentIndexNumber").takeIf { json.has("ParentIndexNumber") && it > 0 },
            indexNumber = json.optInt("IndexNumber").takeIf { json.has("IndexNumber") && it > 0 },
            productionYear = json.optInt("ProductionYear").takeIf { json.has("ProductionYear") && it > 0 },
            runTimeTicks = json.optLong("RunTimeTicks"),
            playbackPositionTicks = userData?.optLong("PlaybackPositionTicks") ?: 0L,
            mediaSources = sources,
            chapters = chapters,
            streams = streams
        )
    }

    private fun fetchPlaybackInfo(id: String, details: EmbyItemDetails): Pair<String, List<EmbySource>> {
        val body = buildPlaybackInfoBody()
        val path = "/Items/${encode(id)}/PlaybackInfo?UserId=${encode(session.userId)}"
        val json = try {
            embyJson("POST", path, body.toString())
        } catch (e: Exception) {
            null
        }
        if (json == null) {
            return Pair("", details.mediaSources)
        }
        val sources = parseSources(json.optJSONArray("MediaSources"))
        val sessionId = json.optString("PlaySessionId")
        return Pair(sessionId, sources.ifEmpty { details.mediaSources })
    }

    private fun buildPlaybackInfoBody(): JSONObject {
        val directProfiles = JSONArray()
        directProfiles.put(JSONObject()
            .put("Container", "mp4,mkv,mov,m4v,webm,ts,m2ts,avi,flv,wmv,3gp,mpg,mpeg")
            .put("Type", "Video")
            .put("VideoCodec", "h264,hevc,vp8,vp9,av1,mpeg4,msmpeg4v3,vc1")
            .put("AudioCodec", "aac,mp3,ac3,eac3,flac,opus,vorbis,pcm_s16le,pcm_s24le,pcm_s32le"))
        val transcodeProfiles = JSONArray()
        transcodeProfiles.put(JSONObject()
            .put("Container", "ts")
            .put("Type", "Video")
            .put("VideoCodec", "h264")
            .put("AudioCodec", "aac")
            .put("Protocol", "hls")
            .put("Context", "Streaming")
            .put("MaxAudioChannels", "2")
            .put("MinSegments", "1")
            .put("BreakOnNonKeyFrames", true))
        val subtitleProfiles = JSONArray()
        for (format in listOf("srt", "subrip", "vtt", "webvtt", "ass", "ssa", "ttml")) {
            subtitleProfiles.put(JSONObject().put("Format", format).put("Method", "External"))
            subtitleProfiles.put(JSONObject().put("Format", format).put("Method", "Embed"))
        }
        return JSONObject()
            .put("UserId", session.userId)
            .put("MaxStreamingBitrate", 120_000_000)
            .put("EnableDirectPlay", true)
            .put("EnableDirectStream", true)
            .put("EnableTranscoding", true)
            .put("AllowVideoStreamCopy", true)
            .put("AllowAudioStreamCopy", true)
            .put("AutoOpenLiveStream", true)
            .put("DeviceProfile", JSONObject()
                .put("Name", "Emby External Launcher Android")
                .put("MaxStreamingBitrate", 120_000_000)
                .put("DirectPlayProfiles", directProfiles)
                .put("TranscodingProfiles", transcodeProfiles)
                .put("SubtitleProfiles", subtitleProfiles)
                .put("CodecProfiles", JSONArray())
                .put("ContainerProfiles", JSONArray())
                .put("ResponseProfiles", JSONArray()))
    }

    private fun resolvePlayback(details: EmbyItemDetails, source: EmbySource): ResolvedPlayback? {
        val base = session.serverUrl.trimEnd('/')
        val sourceId = source.id.ifBlank { details.mediaSources.firstOrNull()?.id.orEmpty() }
        val container = source.container.ifBlank { "mp4" }.trim('.')
        val direct = source.directStreamUrl.ifBlank {
            if (source.supportsDirectPlay || source.supportsDirectStream) {
                "/Videos/${encode(details.id)}/stream.$container?Static=true&MediaSourceId=${encode(sourceId)}" +
                    "&DeviceId=${encode(authClient.deviceId)}"
            } else ""
        }
        val transcode = source.transcodingUrl
        val useDirect = direct.isNotBlank() && (source.supportsDirectPlay || source.supportsDirectStream)
        val useTranscode = !useDirect && transcode.isNotBlank()
        if (!useDirect && !useTranscode) return null
        val rawUrl = if (useDirect) direct else transcode
        val absolute = if (rawUrl.startsWith("http://", true) || rawUrl.startsWith("https://", true)) {
            rawUrl
        } else {
            base + "/" + rawUrl.trimStart('/')
        }
        val withToken = ensureApiKey(absolute)
        val lower = withToken.lowercase(Locale.US)
        val mime = when {
            lower.contains(".m3u8") -> MimeTypes.APPLICATION_M3U8
            else -> null
        }
        val method = when {
            useDirect && source.supportsDirectPlay -> "DirectPlay"
            useDirect -> "DirectStream"
            else -> "Transcode"
        }
        return ResolvedPlayback(
            url = withToken,
            mimeType = mime,
            mediaSourceId = sourceId,
            playMethod = method,
            isTranscode = useTranscode,
            source = source
        )
    }

    private fun ensureApiKey(url: String): String {
        if (url.contains("api_key=", ignoreCase = true) || url.contains("X-Emby-Token", ignoreCase = true)) return url
        val separator = if (url.contains("?")) "&" else "?"
        return url + separator + "api_key=" + encode(session.accessToken)
    }

    private fun buildSubtitleConfigurations(details: EmbyItemDetails, source: EmbySource): List<MediaItem.SubtitleConfiguration> {
        val result = mutableListOf<MediaItem.SubtitleConfiguration>()
        val sourceId = source.id.ifBlank { details.mediaSources.firstOrNull()?.id.orEmpty() }
        val base = session.serverUrl.trimEnd('/')
        for (stream in source.streams) {
            if (!stream.type.equals("Subtitle", ignoreCase = true)) continue
            if (stream.index < 0) continue
            val codec = stream.codec.lowercase(Locale.US)
            val (ext, mime) = when (codec) {
                "srt", "subrip" -> Pair("srt", MimeTypes.APPLICATION_SUBRIP)
                "vtt", "webvtt" -> Pair("vtt", MimeTypes.TEXT_VTT)
                "ass", "ssa" -> Pair("ass", MimeTypes.TEXT_SSA)
                "ttml" -> Pair("ttml", MimeTypes.APPLICATION_TTML)
                else -> continue // bitmap formats (pgs/dvdsub) are not side-loadable text tracks
            }
            var rawUrl = stream.deliveryUrl.ifBlank {
                "/Videos/${encode(details.id)}/${encode(sourceId)}/Subtitles/${stream.index}/Stream.$ext"
            }
            if (!rawUrl.startsWith("http://", true) && !rawUrl.startsWith("https://", true)) {
                rawUrl = base + "/" + rawUrl.trimStart('/')
            }
            rawUrl = ensureApiKey(rawUrl)
            val builder = MediaItem.SubtitleConfiguration.Builder(Uri.parse(rawUrl))
                .setMimeType(mime)
                .setId("emby-sub-${stream.index}")
                .setLabel(stream.displayTitle.ifBlank { stream.language.ifBlank { "Subtitle ${stream.index}" } })
                .setLanguage(stream.language.ifBlank { null })
            if (stream.isDefault) builder.setSelectionFlags(C.SELECTION_FLAG_DEFAULT)
            result.add(builder.build())
        }
        return result
    }

    private fun loadEpisodeQueue(details: EmbyItemDetails): List<String> {
        if (details.type.equals("Episode", ignoreCase = true) && details.seriesId.isNotBlank()) {
            try {
                val season = if (details.seasonId.isNotBlank()) "&SeasonId=${encode(details.seasonId)}" else ""
                val url = "/Shows/${encode(details.seriesId)}/Episodes?UserId=${encode(session.userId)}$season"
                val json = embyJson("GET", url, null)
                val items = json?.optJSONArray("Items")
                if (items != null) {
                    val ids = mutableListOf<String>()
                    for (i in 0 until items.length()) {
                        val id = items.optJSONObject(i)?.optString("Id").orEmpty()
                        if (id.isNotBlank()) ids.add(id)
                    }
                    if (ids.isNotEmpty()) return ids
                }
            } catch (_: Exception) { }
        }
        return if (queueItemIds.isNotEmpty()) queueItemIds.toList() else listOf(details.id)
    }

    // ------------------------------------------------------------------ emby REST + reporting

    private fun embyJson(method: String, path: String, body: String?): JSONObject? {
        val url = URL(session.serverUrl.trimEnd('/') + path)
        val connection = url.openConnection() as HttpURLConnection
        try {
            connection.requestMethod = method
            connection.connectTimeout = 8_000
            connection.readTimeout = 15_000
            connection.useCaches = false
            connection.setRequestProperty("X-Emby-Token", session.accessToken)
            connection.setRequestProperty("Accept", "application/json")
            connection.setRequestProperty("Accept-Encoding", "identity")
            connection.setRequestProperty("User-Agent", "Emby External Launcher/1.0.0 (Android Media3)")
            if (method == "POST") {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                val bytes = (body ?: "{}").toByteArray(Charsets.UTF_8)
                connection.setFixedLengthStreamingMode(bytes.size)
                connection.outputStream.use { it.write(bytes) }
            }
            val status = connection.responseCode
            val stream = if (status in 200..299) connection.inputStream else connection.errorStream
            val text = stream?.use { readLimited(it, 4 * 1024 * 1024) } ?: ""
            if (status !in 200..299) {
                val message = try {
                    JSONObject(text).optString("Message").ifBlank { "HTTP $status" }
                } catch (_: Exception) { "HTTP $status" }
                throw IllegalStateException("Emby server error: $message")
            }
            if (text.isBlank()) return JSONObject()
            return JSONObject(text)
        } finally {
            try { connection.disconnect() } catch (_: Exception) { }
        }
    }

    private fun embyPostNoContent(path: String, body: JSONObject) {
        val url = URL(session.serverUrl.trimEnd('/') + path)
        val connection = url.openConnection() as HttpURLConnection
        try {
            connection.requestMethod = "POST"
            connection.connectTimeout = 8_000
            connection.readTimeout = 12_000
            connection.useCaches = false
            connection.doOutput = true
            connection.setRequestProperty("X-Emby-Token", session.accessToken)
            connection.setRequestProperty("Accept", "application/json")
            connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
            connection.setRequestProperty("User-Agent", "Emby External Launcher/1.0.0 (Android Media3)")
            val bytes = body.toString().toByteArray(Charsets.UTF_8)
            connection.setFixedLengthStreamingMode(bytes.size)
            connection.outputStream.use { it.write(bytes) }
            val status = connection.responseCode
            try { (if (status in 200..299) connection.inputStream else connection.errorStream)?.use { it.readBytes() } } catch (_: Exception) { }
        } finally {
            try { connection.disconnect() } catch (_: Exception) { }
        }
    }

    private fun reportPlaybackStart(positionMs: Long, paused: Boolean) {
        val item = currentItem ?: return
        val playbackInfo = currentPlayback ?: return
        val payload = baseReportPayload(item, playbackInfo, positionMs, paused).apply {
            put("PlayMethod", playbackInfo.playMethod)
            put("CanSeek", true)
            put("PlaySessionId", playSessionId)
        }
        val sessionId = playSessionId
        reportExecutor.execute {
            try {
                if (sessionId.isNotBlank()) embyPostNoContent("/Sessions/Playing", payload)
            } catch (_: Exception) { }
        }
    }

    private fun reportProgress(eventName: String, paused: Boolean) {
        val item = currentItem ?: return
        val playbackInfo = currentPlayback ?: return
        val position = if (paused) lastKnownPositionMs else player.currentPosition.coerceAtLeast(0L)
        val payload = baseReportPayload(item, playbackInfo, position, paused).apply {
            put("EventName", eventName)
            if (playSessionId.isNotBlank()) put("PlaySessionId", playSessionId)
        }
        lastReportedPositionMs = position
        lastProgressReportAt = System.currentTimeMillis()
        reportExecutor.execute {
            try { embyPostNoContent("/Sessions/Playing/Progress", payload) } catch (_: Exception) { }
        }
    }

    private fun reportPlaybackStopped(positionMs: Long) {
        val item = currentItem ?: return
        val playbackInfo = currentPlayback ?: return
        val payload = JSONObject()
            .put("ItemId", item.id)
            .put("MediaSourceId", playbackInfo.mediaSourceId)
            .put("PlaySessionId", playSessionId)
            .put("PositionTicks", positionMs * 10_000L)
            .put("CanSeek", true)
        reportExecutor.execute {
            try { embyPostNoContent("/Sessions/Playing/Stopped", payload) } catch (_: Exception) { }
        }
    }

    private fun baseReportPayload(
        item: EmbyItemDetails,
        playbackInfo: ResolvedPlayback,
        positionMs: Long,
        paused: Boolean
    ): JSONObject {
        val payload = JSONObject()
            .put("ItemId", item.id)
            .put("MediaSourceId", playbackInfo.mediaSourceId)
            .put("PositionTicks", (positionMs.coerceAtLeast(0L)) * 10_000L)
            .put("IsPaused", paused)
            .put("IsMuted", muted)
            .put("VolumeLevel", ((if (muted) 0f else player.volume) * 100).toInt().coerceIn(0, 100))
            .put("PlayMethod", playbackInfo.playMethod)
        selectedAudioStreamIndex?.let { payload.put("AudioStreamIndex", it) }
        selectedSubtitleStreamIndex?.let { payload.put("SubtitleStreamIndex", it) }
        return payload
    }

    // ------------------------------------------------------------------ player callbacks

    override fun onPlaybackStateChanged(playbackState: Int) {
        when (playbackState) {
            Player.STATE_BUFFERING -> {
                isBuffering = true
                showLoading(true)
            }
            Player.STATE_READY -> {
                isBuffering = false
                showLoading(false)
                hideError()
            }
            Player.STATE_ENDED -> {
                isBuffering = false
                showLoading(false)
                lastKnownPositionMs = player.duration.coerceAtLeast(0L)
                reportPlaybackStopped(lastKnownPositionMs)
                showControls()
                if (hasAdjacent(1)) {
                    playAdjacent(1)
                } else {
                    updatePlayPauseIcon()
                }
            }
            Player.STATE_IDLE -> {
                isBuffering = false
                showLoading(false)
            }
        }
        updatePlayPauseIcon()
    }

    override fun onIsPlayingChanged(isPlaying: Boolean) {
        updatePlayPauseIcon()
        if (isPlaying) {
            scheduleHideControls()
        } else {
            mainHandler.removeCallbacks(hideControlsRunnable)
            if (!isBuffering && errorOverlay.visibility != View.VISIBLE) showControls()
        }
    }

    override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
        updatePlayPauseIcon()
        if (!playWhenReady) {
            lastKnownPositionMs = player.currentPosition.coerceAtLeast(0L)
            if (player.playbackState == Player.STATE_READY) reportProgress("Pause", true)
            mainHandler.removeCallbacks(hideControlsRunnable)
            showControls()
        } else if (player.playbackState == Player.STATE_READY) {
            reportProgress("Unpause", false)
            scheduleHideControls()
        }
    }

    override fun onPlayerError(error: PlaybackException) {
        isBuffering = false
        showLoading(false)
        lastKnownPositionMs = player.currentPosition.coerceAtLeast(0L)
        reportProgress("Pause", true)
        val message = when {
            error.errorCode == PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_FAILED ||
                error.errorCode == PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_TIMEOUT ||
                error.errorCode == PlaybackException.ERROR_CODE_IO_UNSPECIFIED ->
                "The connection to Emby was interrupted. Check your network and retry to resume from the saved position."
            error.errorCode == PlaybackException.ERROR_CODE_IO_BAD_HTTP_STATUS ->
                "The Emby stream was rejected (${error.errorCodeName}). The session may have expired or the source is unavailable."
            error.errorCode == PlaybackException.ERROR_CODE_DECODING_FAILED ||
                error.errorCode == PlaybackException.ERROR_CODE_DECODER_INIT_FAILED ->
                "This device could not decode the video or audio stream."
            else -> "Playback could not continue (${error.errorCodeName})."
        }
        showError(message, true)
        showControls()
    }

    override fun onTracksChanged(tracks: Tracks) {
        // Track lists are built on demand from player.currentTracks, so no
        // cached state is required; update progress metadata mapping here.
    }

    override fun onCues(cueGroup: CueGroup) {
        val text = cueGroup.cues.mapNotNull { cue -> cue.text?.toString() }.filter { it.isNotBlank() }
            .joinToString("\n")
        val bitmap = cueGroup.cues.firstNotNullOfOrNull { it.bitmap }
        if (suppressNextCueClear && text.isEmpty() && bitmap == null) {
            suppressNextCueClear = false
            return
        }
        val transition = CueTransition(player.currentPosition.coerceAtLeast(0L), text, bitmap)
        if (subtitleTransitions.isEmpty() ||
            subtitleTransitions.last().text != transition.text ||
            subtitleTransitions.last().text.isNotEmpty() ||
            text.isNotEmpty() || bitmap != null) {
            subtitleTransitions.add(transition)
        }
        val cutoff = player.currentPosition - 120_000L
        while (subtitleTransitions.size > 240 && subtitleTransitions.first().positionMs < cutoff) {
            subtitleTransitions.removeAt(0)
        }
        updateSubtitleOverlay()
    }

    override fun onVideoSizeChanged(videoSize: VideoSize) {
        // PlayerView preserves the source aspect ratio using the selected resize mode.
    }

    override fun onPositionDiscontinuity(reason: Int) {
        if (reason == Player.DISCONTINUITY_REASON_SEEK) {
            subtitleTransitions.clear()
            currentSubtitleText = ""
            currentSubtitleBitmap = null
            updateSubtitleOverlay()
        }
    }

    private fun updateSubtitleOverlay() {
        if (subtitleTransitions.isEmpty()) {
            currentSubtitleText = ""
            currentSubtitleBitmap = null
        } else {
            val rawPosition = (player.currentPosition - subtitleOffsetMs).coerceAtLeast(0L)
            var active: CueTransition? = null
            for (transition in subtitleTransitions) {
                if (transition.positionMs <= rawPosition) active = transition else break
            }
            currentSubtitleText = active?.text.orEmpty()
            currentSubtitleBitmap = active?.bitmap
        }
        val hasText = currentSubtitleText.isNotBlank()
        val hasBitmap = currentSubtitleBitmap != null
        if (!hasText && !hasBitmap) {
            subtitleContainer.visibility = View.GONE
            subtitleText.visibility = View.GONE
            subtitleImage.visibility = View.GONE
            return
        }
        subtitleContainer.visibility = View.VISIBLE
        if (hasBitmap) {
            subtitleImage.setImageBitmap(currentSubtitleBitmap)
            subtitleImage.visibility = View.VISIBLE
        } else {
            subtitleImage.visibility = View.GONE
        }
        if (hasText) {
            subtitleText.text = currentSubtitleText
            subtitleText.visibility = View.VISIBLE
        } else {
            subtitleText.visibility = View.GONE
        }
    }

    // ------------------------------------------------------------------ controls

    private fun userAction(action: () -> Unit) {
        showControls()
        action()
        scheduleHideControls()
    }

    private fun togglePlayPause() {
        if (!isPrepared) return
        if (player.playbackState == Player.STATE_ENDED) {
            player.seekTo(0)
            player.play()
        } else if (player.isPlaying) {
            player.pause()
        } else {
            if (player.playbackState == Player.STATE_IDLE) player.prepare()
            player.play()
        }
        updatePlayPauseIcon()
        scheduleHideControls()
    }

    private fun updatePlayPauseIcon() {
        val showPause = player.playWhenReady && player.playbackState != Player.STATE_ENDED
        playPauseBtn.setImageResource(if (showPause) R.drawable.ic_pause else R.drawable.ic_play)
    }

    private fun seekBy(deltaMs: Long) {
        val duration = player.duration
        val max = if (duration > 0) duration else Long.MAX_VALUE
        val target = (player.currentPosition + deltaMs).coerceIn(0L, max)
        player.seekTo(target)
        lastKnownPositionMs = target
        subtitleTransitions.clear()
        updateSubtitleOverlay()
        updateProgressUi()
        reportProgress("Seek", !player.isPlaying)
    }

    private fun toggleMute() {
        muted = !muted
        if (muted) {
            lastNonZeroVolume = player.volume.coerceAtLeast(0.05f)
            player.volume = 0f
            volumeSeekBar.progress = 0
        } else {
            player.volume = lastNonZeroVolume.coerceIn(0.05f, 1f)
            volumeSeekBar.progress = (player.volume * 100).toInt().coerceIn(1, 100)
        }
        updateVolumeIcon()
        reportProgress("VolumeChange", !player.isPlaying)
    }

    private fun updateVolumeIcon() {
        muteBtn.setImageResource(if (muted || player.volume <= 0.001f) R.drawable.ic_mute else R.drawable.ic_volume)
    }

    private fun updateChapterUi() {
        if (chapters.isEmpty()) {
            chapterText.text = "No chapters"
            chapterPrevBtn.alpha = 0.35f
            chapterNextBtn.alpha = 0.35f
            currentChapterIndex = -1
            return
        }
        val ticks = player.currentPosition.coerceAtLeast(0L) * 10_000L
        var index = 0
        for (i in chapters.indices) {
            if (chapters[i].startTicks <= ticks) index = i else break
        }
        currentChapterIndex = index
        val chapter = chapters.getOrNull(index)
        chapterText.text = chapter?.name?.ifBlank { "Chapter ${index + 1}" } ?: "Chapter ${index + 1}"
        chapterPrevBtn.alpha = if (index > 0) 1f else 0.35f
        chapterNextBtn.alpha = if (index + 1 < chapters.size) 1f else 0.35f
    }

    private fun seekChapter(direction: Int) {
        if (chapters.isEmpty()) return
        updateChapterUi()
        val targetIndex = (currentChapterIndex + direction).coerceIn(0, chapters.size - 1)
        if (targetIndex == currentChapterIndex) return
        val targetMs = (chapters[targetIndex].startTicks / 10_000L).coerceAtLeast(0L)
        player.seekTo(targetMs)
        lastKnownPositionMs = targetMs
        subtitleTransitions.clear()
        updateSubtitleOverlay()
        updateChapterUi()
        reportProgress("Seek", !player.isPlaying)
    }

    private fun updateProgressUi() {
        val position = if (isSeeking) lastKnownPositionMs else player.currentPosition.coerceAtLeast(0L)
        val duration = player.duration
        if (!isSeeking) {
            if (duration > 0) {
                val progress = ((position.coerceIn(0L, duration) * 1000L) / duration).toInt()
                seekBar.progress = progress.coerceIn(0, 1000)
            } else {
                seekBar.progress = 0
            }
            currentTimeText.text = formatTime(position)
            durationText.text = if (duration > 0) formatTime(duration) else "--:--"
        }
        updateChapterUi()
        updateAdjacentButtons()
        updateSubtitleOverlay()
        if (player.isPlaying && !isSeeking) {
            lastKnownPositionMs = position
            if (System.currentTimeMillis() - lastProgressReportAt >= PROGRESS_INTERVAL_MS &&
                kotlin.math.abs(position - lastReportedPositionMs) > 1_000L) {
                reportProgress("TimeUpdate", false)
            }
        }
    }

    private fun updateAdjacentButtons() {
        val hasPrev = hasAdjacent(-1)
        val hasNext = hasAdjacent(1)
        prevBtn.alpha = if (hasPrev) 1f else 0.35f
        nextBtn.alpha = if (hasNext) 1f else 0.35f
    }

    private fun hasAdjacent(direction: Int): Boolean {
        val queue = effectiveQueue()
        if (queue.size <= 1) return false
        val index = queue.indexOf(itemId)
        if (index < 0) return false
        val target = index + direction
        return target in queue.indices
    }

    private fun effectiveQueue(): List<String> {
        return if (episodeQueue.isNotEmpty()) episodeQueue else queueItemIds
    }

    private fun playAdjacent(direction: Int) {
        val queue = effectiveQueue()
        if (queue.size <= 1) {
            Toast.makeText(this, if (direction < 0) "No previous episode" else "No next episode", Toast.LENGTH_SHORT).show()
            return
        }
        val index = queue.indexOf(itemId)
        if (index < 0) return
        val target = index + direction
        if (target !in queue.indices) {
            Toast.makeText(this, if (direction < 0) "No previous episode" else "No next episode", Toast.LENGTH_SHORT).show()
            return
        }
        val position = player.currentPosition.coerceAtLeast(0L)
        lastKnownPositionMs = position
        reportPlaybackStopped(position)
        loadItem(queue[target], null)
    }

    private fun toggleRotation() {
        val currentlyLandscape = resources.configuration.orientation == Configuration.ORIENTATION_LANDSCAPE
        requestedOrientation = if (currentlyLandscape) {
            ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
        } else {
            ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
        }
        val nowLandscape = requestedOrientation == ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
        applyImmersive(nowLandscape && isImmersive)
        showControls()
        Toast.makeText(this, if (nowLandscape) "Landscape" else "Portrait", Toast.LENGTH_SHORT).show()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        setupInsets()
        playerView.requestLayout()
        showControls()
    }

    private fun toggleFullscreen() {
        isImmersive = !isImmersive
        applyImmersive(isImmersive)
        fullscreenBtn.setImageResource(R.drawable.ic_fullscreen)
        Toast.makeText(this, if (isImmersive) "Fullscreen" else "Controls visible with system bars", Toast.LENGTH_SHORT).show()
    }

    private fun applyImmersive(enabled: Boolean) {
        isImmersive = enabled
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val controller = window.insetsController
            if (enabled) {
                controller?.hide(WindowInsets.Type.systemBars())
                controller?.systemBarsBehavior =
                    WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            } else {
                controller?.show(WindowInsets.Type.systemBars())
            }
        } else {
            @Suppress("DEPRECATION")
            val flags = if (enabled) {
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE or
                    View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
            } else 0
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = flags
        }
    }

    private fun cycleDisplayMode() {
        val modes = listOf(
            Pair(AspectRatioFrameLayout.RESIZE_MODE_FIT, "Fit (original aspect)"),
            Pair(AspectRatioFrameLayout.RESIZE_MODE_ZOOM, "Zoom (crop, aspect preserved)"),
            Pair(AspectRatioFrameLayout.RESIZE_MODE_FILL, "Stretch")
        )
        displayModeIndex = (displayModeIndex + 1) % modes.size
        playerView.resizeMode = modes[displayModeIndex].first
        playerView.requestLayout()
        Toast.makeText(this, modes[displayModeIndex].second, Toast.LENGTH_SHORT).show()
    }

    private fun showControls() {
        controlsVisible = true
        controlsRoot.visibility = View.VISIBLE
        controlsRoot.animate().alpha(1f).setDuration(160).start()
        controlsRoot.isClickable = true
        val params = subtitleContainer.layoutParams as? FrameLayout.LayoutParams
        if (params != null) {
            params.bottomMargin = dp(112)
            subtitleContainer.layoutParams = params
        }
        scheduleHideControls()
    }

    private fun hideControls() {
        if (errorOverlay.visibility == View.VISIBLE || isSeeking) return
        controlsVisible = false
        controlsRoot.animate().alpha(0f).setDuration(200).withEndAction {
            if (!controlsVisible) {
                controlsRoot.visibility = View.INVISIBLE
                controlsRoot.isClickable = false
            }
        }.start()
        val params = subtitleContainer.layoutParams as? FrameLayout.LayoutParams
        if (params != null) {
            params.bottomMargin = dp(34)
            subtitleContainer.layoutParams = params
        }
    }

    private fun toggleControls() {
        if (controlsVisible) {
            if (player.isPlaying) hideControls() else showControls()
        } else {
            showControls()
        }
    }

    private fun scheduleHideControls() {
        mainHandler.removeCallbacks(hideControlsRunnable)
        if (player.isPlaying && controlsVisible && errorOverlay.visibility != View.VISIBLE) {
            mainHandler.postDelayed(hideControlsRunnable, CONTROLS_HIDE_DELAY_MS)
        }
    }

    private fun showLoading(show: Boolean) {
        bufferingSpinner.visibility = if (show) View.VISIBLE else View.GONE
    }

    private fun showError(message: String, retryable: Boolean) {
        errorOverlay.visibility = View.VISIBLE
        errorTitle.text = "Playback interrupted"
        errorText.text = message
        errorRetryBtn.visibility = if (retryable) View.VISIBLE else View.GONE
        controlsRoot.animate().alpha(1f).setDuration(150).start()
        controlsRoot.visibility = View.VISIBLE
        controlsVisible = true
        controlsRoot.isClickable = true
    }

    private fun hideError() {
        errorOverlay.visibility = View.GONE
    }

    private fun retryPlayback() {
        hideError()
        val resume = lastKnownPositionMs
        if (currentItem != null && currentPlayback != null) {
            // Refresh PlaybackInfo/stream URL so an expired transcode session or
            // interrupted network source recovers cleanly while keeping position.
            loadItem(itemId, resume)
        } else {
            loadItem(itemId, resume)
        }
    }

    private fun friendlyLoadError(error: Exception): String {
        val message = error.message.orEmpty()
        return when {
            message.contains("timed out", ignoreCase = true) || message.contains("timeout", ignoreCase = true) ->
                "The Emby server did not respond in time. Check the network and retry."
            message.contains("HTTP 401", ignoreCase = true) ->
                "Your Emby session expired. Go back and sign in again."
            message.contains("Failed to connect", ignoreCase = true) ||
                message.contains("Unable to resolve host", ignoreCase = true) ||
                message.contains("Network is unreachable", ignoreCase = true) ->
                "Could not reach the Emby server. Check your network connection and retry."
            message.isNotBlank() -> message
            else -> "Playback could not be loaded. Retry from this position."
        }
    }

    // ------------------------------------------------------------------ track/subtitle/speed dialogs

    private fun showAudioTracksDialog() {
        val tracks = collectTrackGroups(C.TRACK_TYPE_AUDIO)
        if (tracks.isEmpty()) {
            Toast.makeText(this, "No audio tracks available", Toast.LENGTH_SHORT).show()
            return
        }
        val entries = tracks.mapIndexed { index, group ->
            val format = group.getTrackFormat(0)
            val label = format.label?.takeIf { it.isNotBlank() }
                ?: format.language?.takeIf { it.isNotBlank() }?.uppercase(Locale.US)
                ?: "Audio ${index + 1}"
            val extras = listOfNotNull(
                format.language?.takeIf { it.isNotBlank() && it != label }?.uppercase(Locale.US),
                format.codecs?.takeIf { it.isNotBlank() }
            ).joinToString(" · ")
            Pair(if (extras.isNotBlank()) "$label · $extras" else label, group.isSelected)
        }
        showGlassOptionsDialog("Audio tracks", entries) { selected ->
            val group = tracks[selected]
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .clearOverridesOfType(C.TRACK_TYPE_AUDIO)
                .setOverrideForType(TrackSelectionOverride(group.mediaTrackGroup, 0))
                .build()
            selectedAudioStreamIndex = mapStreamIndex(group, C.TRACK_TYPE_AUDIO)
            reportProgress("AudioTrackChange", !player.isPlaying)
        }
    }

    private fun showSubtitleDialog() {
        val tracks = collectTrackGroups(C.TRACK_TYPE_TEXT)
        val entries = mutableListOf<Pair<String, Boolean>>()
        val currentSelected = player.currentTracks.groups.any { it.type == C.TRACK_TYPE_TEXT && it.isSelected }
        entries.add(Pair("Off", !currentSelected))
        val optionGroups = mutableListOf<Tracks.Group?>()
        optionGroups.add(null)
        for ((index, group) in tracks.withIndex()) {
            val format = group.getTrackFormat(0)
            val label = format.label?.takeIf { it.isNotBlank() }
                ?: format.language?.takeIf { it.isNotBlank() }?.uppercase(Locale.US)
                ?: "Subtitle ${index + 1}"
            val language = format.language?.takeIf { it.isNotBlank() && it != label }?.uppercase(Locale.US)
            entries.add(Pair(if (language != null) "$label · $language" else label, group.isSelected))
            optionGroups.add(group)
        }
        showGlassOptionsDialogWithFooter("Subtitles", entries, buildSubtitleOffsetFooter()) { selected ->
            val builder = player.trackSelectionParameters.buildUpon()
                .clearOverridesOfType(C.TRACK_TYPE_TEXT)
            val group = optionGroups.getOrNull(selected)
            if (group == null) {
                builder.setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
                selectedSubtitleStreamIndex = null
            } else {
                builder.setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false)
                builder.setOverrideForType(TrackSelectionOverride(group.mediaTrackGroup, 0))
                selectedSubtitleStreamIndex = mapStreamIndex(group, C.TRACK_TYPE_TEXT)
            }
            player.trackSelectionParameters = builder.build()
            suppressNextCueClear = false
            subtitleTransitions.clear()
            updateSubtitleOverlay()
            reportProgress("SubtitleTrackChange", !player.isPlaying)
        }
    }

    private fun buildSubtitleOffsetFooter(): View {
        val container = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(4), dp(12), dp(4), dp(4))
        }
        val label = TextView(this).apply {
            text = "Subtitle sync"
            setTextColor(Color.parseColor("#C9DAD4"))
            textSize = 11f
            layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
        }
        val minus = TextView(this).apply {
            text = "−100ms"
            setTextColor(Color.parseColor("#EAFFEF"))
            textSize = 11f
            setPadding(dp(10), dp(8), dp(10), dp(8))
            setBackgroundResource(R.drawable.bg_glass_button)
            setOnClickListener { changeSubtitleOffset(-100L) }
        }
        val value = TextView(this).apply {
            text = formatSubtitleOffset()
            setTextColor(Color.parseColor("#8CE8A2"))
            textSize = 11f
            gravity = Gravity.CENTER
            minWidth = dp(64)
        }
        subtitleOffsetValueView = value
        val plus = TextView(this).apply {
            text = "+100ms"
            setTextColor(Color.parseColor("#EAFFEF"))
            textSize = 11f
            setPadding(dp(10), dp(8), dp(10), dp(8))
            setBackgroundResource(R.drawable.bg_glass_button)
            setOnClickListener { changeSubtitleOffset(100L) }
        }
        container.addView(label)
        container.addView(minus)
        container.addView(value)
        container.addView(plus)
        return container
    }

    private fun changeSubtitleOffset(deltaMs: Long) {
        subtitleOffsetMs = (subtitleOffsetMs + deltaMs).coerceIn(-5_000L, 5_000L)
        updateSubtitleOverlay()
        Toast.makeText(this, "Subtitle offset ${formatSubtitleOffset()}", Toast.LENGTH_SHORT).show()
        subtitleOffsetValueView?.text = formatSubtitleOffset()
    }

    private fun formatSubtitleOffset(): String {
        val sign = if (subtitleOffsetMs > 0) "+" else ""
        return "$sign${subtitleOffsetMs}ms"
    }

    private fun showSpeedDialog() {
        val speeds = listOf(0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f)
        val entries = speeds.map { Pair(formatSpeed(it), kotlin.math.abs(it - currentSpeed) < 0.01f) }
        showGlassOptionsDialog("Playback speed", entries) { index ->
            currentSpeed = speeds[index]
            player.setPlaybackSpeed(currentSpeed)
            speedBtn.text = formatSpeed(currentSpeed)
            scheduleHideControls()
        }
    }

    private fun formatSpeed(speed: Float): String {
        if (kotlin.math.abs(speed - Math.round(speed)) < 0.01f) return "${speed.toInt()}x"
        return String.format(Locale.US, "%.2f", speed).trimEnd('0').trimEnd('.') + "x"
    }

    private fun collectTrackGroups(type: Int): List<Tracks.Group> {
        val result = mutableListOf<Tracks.Group>()
        for (group in player.currentTracks.groups) {
            if (group.type != type) continue
            if (!group.isSupported) continue
            result.add(group)
        }
        return result
    }

    private fun mapStreamIndex(group: Tracks.Group, type: Int): Int? {
        val format = group.getTrackFormat(0)
        if (type == C.TRACK_TYPE_TEXT) {
            val id = format.id.orEmpty()
            if (id.startsWith("emby-sub-")) {
                return id.removePrefix("emby-sub-").toIntOrNull()
            }
        }
        val streams = currentSource?.streams ?: return null
        val targetType = if (type == C.TRACK_TYPE_AUDIO) "Audio" else "Subtitle"
        val candidates = streams.filter { it.type.equals(targetType, ignoreCase = true) }
        format.language?.let { language ->
            val match = candidates.firstOrNull { it.language.equals(language, ignoreCase = true) }
            if (match != null) return match.index
        }
        format.label?.let { label ->
            val match = candidates.firstOrNull { it.displayTitle.equals(label, ignoreCase = true) }
            if (match != null) return match.index
        }
        return candidates.firstOrNull()?.index
    }

    private fun showGlassOptionsDialog(title: String, entries: List<Pair<String, Boolean>>, onSelect: (Int) -> Unit) {
        showGlassOptionsDialogWithFooter(title, entries, null, onSelect)
    }

    private fun showGlassOptionsDialogWithFooter(
        title: String,
        entries: List<Pair<String, Boolean>>,
        footer: View?,
        onSelect: (Int) -> Unit
    ) {
        try { currentDialog?.dismiss() } catch (_: Exception) { }
        val dialog = Dialog(this, android.R.style.Theme_DeviceDefault_Dialog_NoActionBar)
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(18), dp(18), dp(18), dp(16))
            background = getDrawable(R.drawable.bg_glass_panel)
        }
        val titleView = TextView(this).apply {
            text = title
            setTextColor(Color.WHITE)
            textSize = 16f
            setTypeface(typeface, android.graphics.Typeface.BOLD)
            setPadding(dp(4), 0, dp(4), dp(10))
        }
        root.addView(titleView)
        val scroll = ScrollView(this)
        val list = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        for ((index, entry) in entries.withIndex()) {
            val item = TextView(this).apply {
                text = entry.first
                textSize = 13f
                setTextColor(if (entry.second) Color.parseColor("#8CE8A2") else Color.parseColor("#F1F6F3"))
                setPadding(dp(12), dp(11), dp(12), dp(11))
                setBackgroundResource(R.drawable.bg_glass_button)
                layoutParams = LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT
                ).apply { bottomMargin = dp(6) }
                setOnClickListener {
                    try { dialog.dismiss() } catch (_: Exception) { }
                    onSelect(index)
                }
            }
            if (entry.second) item.text = "✓  ${entry.first}"
            list.addView(item)
        }
        scroll.addView(list, FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT
        ))
        root.addView(scroll, LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT,
            if (entries.size > 7) dp(320) else ViewGroup.LayoutParams.WRAP_CONTENT
        ))
        footer?.let { root.addView(it) }
        dialog.setContentView(root)
        dialog.window?.setBackgroundDrawable(ColorDrawable(Color.TRANSPARENT))
        dialog.window?.setLayout((resources.displayMetrics.widthPixels * 0.9f).toInt(), ViewGroup.LayoutParams.WRAP_CONTENT)
        dialog.window?.setGravity(Gravity.BOTTOM)
        currentDialog = dialog
        dialog.setOnDismissListener { if (currentDialog === dialog) currentDialog = null }
        dialog.show()
    }

    // ------------------------------------------------------------------ helpers

    private fun parseSources(array: JSONArray?): List<EmbySource> {
        if (array == null) return emptyList()
        val sources = mutableListOf<EmbySource>()
        for (i in 0 until array.length()) {
            val obj = array.optJSONObject(i) ?: continue
            val streams = parseStreams(obj.optJSONArray("MediaStreams"))
            val chapters = parseChapters(obj.optJSONArray("Chapters"))
            sources.add(EmbySource(
                id = obj.optString("Id"),
                container = obj.optString("Container"),
                directStreamUrl = obj.optString("DirectStreamUrl"),
                transcodingUrl = obj.optString("TranscodingUrl"),
                supportsDirectPlay = obj.optBoolean("SupportsDirectPlay", false),
                supportsDirectStream = obj.optBoolean("SupportsDirectStream", false),
                supportsTranscoding = obj.optBoolean("SupportsTranscoding", false),
                defaultAudioIndex = if (obj.has("DefaultAudioStreamIndex")) obj.optInt("DefaultAudioStreamIndex") else null,
                defaultSubtitleIndex = if (obj.has("DefaultSubtitleStreamIndex")) obj.optInt("DefaultSubtitleStreamIndex") else null,
                runTimeTicks = obj.optLong("RunTimeTicks"),
                streams = streams,
                chapters = chapters
            ))
        }
        return sources
    }

    private fun parseStreams(array: JSONArray?): List<EmbyMediaStream> {
        if (array == null) return emptyList()
        val result = mutableListOf<EmbyMediaStream>()
        for (i in 0 until array.length()) {
            val obj = array.optJSONObject(i) ?: continue
            result.add(EmbyMediaStream(
                index = obj.optInt("Index", -1),
                type = obj.optString("Type"),
                codec = obj.optString("Codec"),
                language = obj.optString("Language"),
                displayTitle = obj.optString("DisplayTitle"),
                isExternal = obj.optBoolean("IsExternal", false),
                isDefault = obj.optBoolean("IsDefault", false),
                width = if (obj.has("Width")) obj.optInt("Width") else null,
                height = if (obj.has("Height")) obj.optInt("Height") else null,
                deliveryUrl = obj.optString("DeliveryUrl")
            ))
        }
        return result
    }

    private fun parseChapters(array: JSONArray?): List<EmbyChapter> {
        if (array == null) return emptyList()
        val result = mutableListOf<EmbyChapter>()
        for (i in 0 until array.length()) {
            val obj = array.optJSONObject(i) ?: continue
            result.add(EmbyChapter(
                startTicks = obj.optLong("StartPositionTicks"),
                name = obj.optString("Name")
            ))
        }
        return result
    }

    private fun parseQueueIds(raw: String?): MutableList<String> {
        if (raw.isNullOrBlank()) return mutableListOf()
        return try {
            val arr = JSONArray(raw)
            val result = mutableListOf<String>()
            for (i in 0 until arr.length()) {
                val id = arr.optString(i).trim()
                if (id.isNotEmpty() && result.size < 100) result.add(id)
            }
            result
        } catch (_: Exception) { mutableListOf() }
    }

    private fun subtitleLine(details: EmbyItemDetails): String {
        val parts = mutableListOf<String>()
        if (details.type.equals("Episode", ignoreCase = true)) {
            val season = details.parentIndexNumber
            val episode = details.indexNumber
            if (season != null && episode != null) {
                parts.add(String.format(Locale.US, "S%02dE%02d", season, episode))
            }
            if (details.seriesName.isNotBlank()) parts.add(details.seriesName)
        } else {
            details.productionYear?.let { parts.add(it.toString()) }
            if (details.type.isNotBlank()) parts.add(details.type)
        }
        return parts.joinToString(" · ")
    }

    private fun formatTime(ms: Long): String {
        val totalSeconds = (ms.coerceAtLeast(0L) / 1000L)
        val hours = totalSeconds / 3600L
        val minutes = (totalSeconds % 3600L) / 60L
        val seconds = totalSeconds % 60L
        return if (hours > 0) String.format(Locale.US, "%d:%02d:%02d", hours, minutes, seconds)
        else String.format(Locale.US, "%02d:%02d", minutes, seconds)
    }

    private fun encode(value: String): String = URLEncoder.encode(value, "UTF-8")

    private fun readLimited(input: InputStream, limit: Int): String {
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        var total = 0
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            total += read
            if (total > limit) break
            out.write(buffer, 0, read)
        }
        return String(out.toByteArray(), Charsets.UTF_8)
    }

    private fun deviceName(): String {
        val maker = Build.MANUFACTURER?.trim().orEmpty()
        val model = Build.MODEL?.trim().orEmpty()
        return when {
            model.isEmpty() -> "Android device"
            maker.isEmpty() || model.startsWith(maker, ignoreCase = true) -> model
            else -> "$maker $model"
        }
    }

    private fun dp(value: Int): Int = (value * resources.displayMetrics.density).toInt()

    // ------------------------------------------------------------------ lifecycle

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus && isImmersive) applyImmersive(true)
    }

    override fun onStop() {
        super.onStop()
        if (::player.isInitialized) {
            val position = player.currentPosition.coerceAtLeast(0L)
            lastKnownPositionMs = position
            if (player.isPlaying) {
                player.pause()
                reportProgress("Pause", true)
            }
        }
    }

    override fun onBackPressed() {
        finish()
    }

    private fun restoreOrientation() {
        try { requestedOrientation = originalRequestedOrientation } catch (_: Exception) { }
    }

    override fun finish() {
        restoreOrientation()
        super.finish()
    }

    override fun onDestroy() {
        restoreOrientation()
        mainHandler.removeCallbacksAndMessages(null)
        if (::player.isInitialized) {
            val position = if (player.currentPosition > 0) player.currentPosition else lastKnownPositionMs
            reportPlaybackStopped(position)
            try { player.removeListener(this) } catch (_: Exception) { }
            try { playerView.player = null } catch (_: Exception) { }
            try { player.release() } catch (_: Exception) { }
        }
        try { currentDialog?.dismiss() } catch (_: Exception) { }
        ioExecutor.shutdownNow()
        reportExecutor.shutdown()
        super.onDestroy()
    }
}
