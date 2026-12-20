using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Builds the DeviceProfile sent with Emby's <c>POST Items/{id}/PlaybackInfo</c>.
/// The profile advertises the capabilities of the in-app LibVLC engine: broad
/// direct play support, plus HLS/TS and MP4 transcode fallbacks. It follows the
/// documented libmpv reference profile but only declares formats LibVLC can play.
/// </summary>
public static class DeviceProfileFactory
{
    public const long DefaultMaxStreamingBitrate = 120_000_000;

    public static DeviceProfile CreateLibVlcProfile(string name = "Emby External Launcher")
    {
        var profile = new DeviceProfile
        {
            Name = name,
            MaxStreamingBitrate = DefaultMaxStreamingBitrate,
            MusicStreamingTranscodingBitrate = 192_000,
            MaxStaticMusicBitrate = 120_000_000,
            SupportedMediaTypes = "Video,Audio",
            DirectPlayProfiles = new List<DirectPlayProfile>
            {
                // LibVLC demuxes/decodes most containers and codecs directly.
                new() { Type = DlnaProfileType.Video, Container = null, VideoCodec = null, AudioCodec = null },
                new() { Type = DlnaProfileType.Audio, Container = null, AudioCodec = null }
            },
            TranscodingProfiles = new List<TranscodingProfile>
            {
                new()
                {
                    Type = DlnaProfileType.Video,
                    Container = "ts",
                    Protocol = "hls",
                    VideoCodec = "h264,mpeg2video,hevc",
                    AudioCodec = "aac,mp3,ac3",
                    Context = EncodingContext.Streaming,
                    MaxAudioChannels = "6",
                    MinSegments = 1,
                    SegmentLength = 3,
                    BreakOnNonKeyFrames = true
                },
                new()
                {
                    Type = DlnaProfileType.Video,
                    Container = "mp4",
                    Protocol = "http",
                    VideoCodec = "h264",
                    AudioCodec = "aac,mp3",
                    Context = EncodingContext.Streaming,
                    MaxAudioChannels = "6"
                },
                new()
                {
                    Type = DlnaProfileType.Audio,
                    Container = "ts",
                    Protocol = "hls",
                    AudioCodec = "aac",
                    Context = EncodingContext.Streaming,
                    MaxAudioChannels = "6"
                },
                new()
                {
                    Type = DlnaProfileType.Audio,
                    Container = "mp3",
                    Protocol = "http",
                    AudioCodec = "mp3",
                    Context = EncodingContext.Streaming,
                    MaxAudioChannels = "2"
                }
            },
            SubtitleProfiles = new List<SubtitleProfile>
            {
                new() { Format = "srt", Method = SubtitleDeliveryMethod.External },
                new() { Format = "vtt", Method = SubtitleDeliveryMethod.External },
                new() { Format = "ass", Method = SubtitleDeliveryMethod.External },
                new() { Format = "ssa", Method = SubtitleDeliveryMethod.External },
                new() { Format = "srt", Method = SubtitleDeliveryMethod.Embed },
                new() { Format = "ass", Method = SubtitleDeliveryMethod.Embed }
            }
        };

        return profile;
    }
}
