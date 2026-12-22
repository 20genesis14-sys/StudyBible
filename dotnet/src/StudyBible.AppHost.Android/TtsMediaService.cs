using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Android.Views;
using Notification = Android.App.Notification;

namespace StudyBible.AppHost.Android;

/// <summary>
/// Foreground service and media session of the read-aloud (Stage 4 M5): the .NET counterpart
/// of the Flutter audio_service handler (apps/studybible-flutter/lib/tts_media_io.dart). It
/// keeps the process in the foreground while a chapter is read, publishes the reading position
/// to the media session (notification with previous / pause-play / next / stop, lock screen,
/// media buttons) and hands the button presses to <see cref="AndroidTtsPlatform"/>. The verse
/// queue itself stays in the app process: the service is started and fed in-process.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class TtsMediaService : Service
{
    public const string ActionStart = "dev.studybible.tts.START";
    public const string ActionPlay = "dev.studybible.tts.PLAY";
    public const string ActionPause = "dev.studybible.tts.PAUSE";
    public const string ActionPrev = "dev.studybible.tts.PREV";
    public const string ActionNext = "dev.studybible.tts.NEXT";
    public const string ActionStop = "dev.studybible.tts.STOP";

    // Same channel id as the Flutter reader, so a device that saw both apps keeps one channel.
    private const string ChannelId = "dev.studybible.tts";
    private const int NotificationId = 4201;

    private MediaSession? _session;
    private NotificationManager? _notifications;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private int _index;
    private int _total;
    private bool _playing;

    /// <summary>The running service, or null; the platform pushes the media state into it.</summary>
    public static TtsMediaService? Instance { get; private set; }

    public override void OnCreate()
    {
        base.OnCreate();
        Instance = this;
        global::Android.Util.Log.Info("StudyBibleTts", "service create");
        _notifications = (NotificationManager?)GetSystemService(NotificationService);
        CreateChannel();
        _session = new MediaSession(this, "StudyBibleTts");
        _session.SetCallback(new SessionCallback(this), new Handler(Looper.MainLooper!));
        // Without a media button receiver the system hands headset and lock-screen keys to
        // another app's session; the session routes them back to this service. The call is
        // deprecated on Android 11+, where the session callback is preferred, but the older
        // path still decides the routing on devices that run both apps.
#pragma warning disable CA1422
        _session.SetMediaButtonReceiver(MediaButtonIntent());
#pragma warning restore CA1422
        _session.Active = true;
        if (AndroidTtsPlatform.MediaActive)
        {
            _title = AndroidTtsPlatform.MediaTitle;
            _subtitle = AndroidTtsPlatform.MediaSubtitle;
            _index = AndroidTtsPlatform.MediaIndex;
            _total = AndroidTtsPlatform.MediaTotal;
            _playing = AndroidTtsPlatform.MediaPlaying;
        }
        StartForegroundNow();
        PushState();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        string? action = intent?.Action;
        switch (action)
        {
            case ActionStart:
                StartForegroundNow();
                PushState();
                break;
            case ActionPlay:
                AndroidTtsPlatform.Dispatch(ActionPlay);
                break;
            case ActionPause:
                AndroidTtsPlatform.Dispatch(ActionPause);
                break;
            case ActionPrev:
                AndroidTtsPlatform.Dispatch(ActionPrev);
                break;
            case ActionNext:
                AndroidTtsPlatform.Dispatch(ActionNext);
                break;
            case ActionStop:
                AndroidTtsPlatform.Dispatch(ActionStop);
                ClearMedia();
                break;
            case Intent.ActionMediaButton:
                OnMediaButton(intent);
                break;
            default:
                StartForegroundNow();
                break;
        }
        return StartCommandResult.NotSticky;
    }

    // A headset or lock-screen media key arrives as a media button intent of the session;
    // the key picks the queue transition, the same one the notification buttons send.
    private void OnMediaButton(Intent? intent)
    {
        // MediaSessionService sends the pressed key back as the KEY_EVENT extra.
#pragma warning disable CA1422
        Java.Lang.Object? extra = intent?.GetParcelableExtra(Intent.ExtraKeyEvent);
#pragma warning restore CA1422
        if (extra is not KeyEvent key)
        {
            return;
        }
        string action = key.KeyCode switch
        {
            Keycode.MediaPlay => ActionPlay,
            Keycode.MediaPause => ActionPause,
            Keycode.MediaPlayPause => _playing ? ActionPause : ActionPlay,
            Keycode.MediaNext => ActionNext,
            Keycode.MediaFastForward => ActionNext,
            Keycode.MediaPrevious => ActionPrev,
            Keycode.MediaRewind => ActionPrev,
            Keycode.MediaStop => ActionStop,
            Keycode.Headsethook => _playing ? ActionPause : ActionPlay,
            _ => string.Empty,
        };
        if (action.Length == 0)
        {
            return;
        }
        AndroidTtsPlatform.Dispatch(action);
        if (action == ActionStop)
        {
            ClearMedia();
        }
    }

    private PendingIntent MediaButtonIntent()
    {
        var intent = new Intent(this, typeof(TtsMediaService)).SetAction(Intent.ActionMediaButton);
        return PendingIntent.GetService(this, 6, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    /// <summary>Publish the reading position of the queue to the session and the notification.</summary>
    public void UpdateMedia(string title, string subtitle, int index, int total, bool playing)
    {
        _title = title ?? string.Empty;
        _subtitle = subtitle ?? string.Empty;
        _index = index;
        _total = total;
        _playing = playing;
        PushState();
        _notifications?.Notify(NotificationId, BuildNotification());
    }

    /// <summary>The session is closed: drop the notification and leave the foreground.</summary>
    public void ClearMedia()
    {
        global::Android.Util.Log.Info("StudyBibleTts", "service clear");
        _playing = false;
        try
        {
            MediaSession? session = _session;
            if (session is not null)
            {
                PlaybackState.Builder? builder = new PlaybackState.Builder();
                if (builder is not null)
                {
                    builder.SetState(PlaybackStateCode.Stopped, 0, 1f);
                    PlaybackState? stopped = builder.Build();
                    if (stopped is not null)
                    {
                        session.SetPlaybackState(stopped);
                    }
                }
                session.Active = false;
            }
        }
        catch (Exception)
        {
        }
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        // The app was swiped out of recents: stop the reading, or the notification and the
        // player state would hang around without a screen.
        AndroidTtsPlatform.Dispatch(ActionStop);
        ClearMedia();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Instance, this))
        {
            Instance = null;
        }
        try
        {
            _session?.SetCallback(null);
            _session?.Release();
        }
        catch (Exception)
        {
        }
        _session = null;
        base.OnDestroy();
    }

    public override IBinder? OnBind(Intent? intent) => null;

    private void CreateChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O)
        {
            return;
        }
        var channel = new NotificationChannel(ChannelId,
            Localization.Tr("Чтение вслух", "Read aloud"), NotificationImportance.Low)
        {
            Description = Localization.Tr("Уведомление озвучки главы", "Chapter read-aloud notification"),
        };
        channel.SetShowBadge(false);
        _notifications?.CreateNotificationChannel(channel);
    }

    private void StartForegroundNow()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                StartForeground(NotificationId, BuildNotification(), ForegroundService.TypeMediaPlayback);
            }
            else
            {
                StartForeground(NotificationId, BuildNotification());
            }
        }
        catch (Exception)
        {
        }
    }

    private void PushState()
    {
        MediaSession? session = _session;
        if (session is null)
        {
            return;
        }
        try
        {
            MediaMetadata.Builder? metadataBuilder = new MediaMetadata.Builder();
            if (metadataBuilder is not null)
            {
                metadataBuilder.PutString(MediaMetadata.MetadataKeyTitle, _title);
                metadataBuilder.PutString(MediaMetadata.MetadataKeyArtist, _subtitle);
                metadataBuilder.PutString(MediaMetadata.MetadataKeyAlbum, "StudyBible");
                metadataBuilder.PutLong(MediaMetadata.MetadataKeyDuration, Math.Max(1, _total) * 1000L);
                MediaMetadata? metadata = metadataBuilder.Build();
                if (metadata is not null)
                {
                    session.SetMetadata(metadata);
                }
            }
            PlaybackState.Builder? stateBuilder = new PlaybackState.Builder();
            if (stateBuilder is not null)
            {
                stateBuilder.SetActions(PlaybackState.ActionPlayPause | PlaybackState.ActionSkipToNext
                    | PlaybackState.ActionSkipToPrevious | PlaybackState.ActionStop | PlaybackState.ActionPlay
                    | PlaybackState.ActionPause);
                stateBuilder.SetState(_playing ? PlaybackStateCode.Playing : PlaybackStateCode.Paused,
                    Math.Max(0, _index) * 1000L, 1f);
                PlaybackState? state = stateBuilder.Build();
                if (state is not null)
                {
                    session.SetPlaybackState(state);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private Notification BuildNotification()
    {
        var builder = new Notification.Builder(this, ChannelId)
            .SetContentTitle(_title.Length > 0 ? _title : Localization.Tr("Чтение вслух", "Read aloud"))
            .SetContentText(_subtitle)
            .SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)
            .SetContentIntent(OpenAppIntent())
            .SetOngoing(_playing)
            .SetVisibility(NotificationVisibility.Public)
            .SetShowWhen(false);
        builder.AddAction(MediaAction(global::Android.Resource.Drawable.IcMediaPrevious,
            Localization.Tr("Предыдущий стих", "Previous verse"), ActionPrev, 1));
        builder.AddAction(_playing
            ? MediaAction(global::Android.Resource.Drawable.IcMediaPause, Localization.Tr("Пауза", "Pause"), ActionPause, 2)
            : MediaAction(global::Android.Resource.Drawable.IcMediaPlay, Localization.Tr("Продолжить", "Resume"), ActionPlay, 3));
        builder.AddAction(MediaAction(global::Android.Resource.Drawable.IcMediaNext,
            Localization.Tr("Следующий стих", "Next verse"), ActionNext, 4));
        builder.AddAction(MediaAction(global::Android.Resource.Drawable.IcMenuCloseClearCancel,
            Localization.Tr("Стоп", "Stop"), ActionStop, 5));
        MediaSession? session = _session;
        if (session is not null)
        {
            Notification.MediaStyle? style = new Notification.MediaStyle();
            if (style is not null)
            {
                style.SetMediaSession(session.SessionToken);
                style.SetShowActionsInCompactView(0, 1, 2);
                builder.SetStyle(style);
            }
        }
        return builder.Build();
    }

    private PendingIntent OpenAppIntent()
    {
        var intent = new Intent(this, typeof(MainActivity))
            .SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(this, 0, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    private Notification.Action MediaAction(int icon, string title, string action, int requestCode)
    {
        var intent = new Intent(this, typeof(TtsMediaService)).SetAction(action);
        PendingIntent pending = PendingIntent.GetService(this, requestCode, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
        return new Notification.Action.Builder(icon, title, pending).Build()!;
    }

    private sealed class SessionCallback : MediaSession.Callback
    {
        private readonly TtsMediaService _service;

        public SessionCallback(TtsMediaService service) => _service = service;

        public override void OnPlay() => AndroidTtsPlatform.Dispatch(ActionPlay);

        public override void OnPause() => AndroidTtsPlatform.Dispatch(ActionPause);

        public override void OnSkipToNext() => AndroidTtsPlatform.Dispatch(ActionNext);

        public override void OnSkipToPrevious() => AndroidTtsPlatform.Dispatch(ActionPrev);

        public override void OnStop() => AndroidTtsPlatform.Dispatch(ActionStop);
    }
}
