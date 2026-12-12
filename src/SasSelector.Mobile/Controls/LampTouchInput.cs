using System.Runtime.CompilerServices;

namespace SasSelector.Mobile.Controls;

/// <summary>
/// Platform touch input for <see cref="LampTile"/>.
/// Android: MAUI's PointerGestureRecognizer does not deliver touch presses, so the deck lamp owns the
/// gesture itself (tap + 450 ms long press) through the platform view's Touch event.
/// iOS/Mac: UIKit long press recognizer (it cancels the tap automatically) and the MAUI tap is kept.
/// Returns true when the platform hook owns tap AND long press.
/// </summary>
internal static partial class LampTouchInput
{
    internal static bool Attach(View view, Action onTap, Action onLongPress)
    {
#if ANDROID
        return AttachAndroid(view, onTap, onLongPress);
#elif IOS || MACCATALYST
        return AttachIos(view, onLongPress);
#else
        _ = view;
        _ = onTap;
        _ = onLongPress;
        return false;
#endif
    }

    internal static void Detach(View view)
    {
#if ANDROID
        DetachAndroid(view);
#elif IOS || MACCATALYST
        DetachIos(view);
#else
        _ = view;
#endif
    }

#if ANDROID
    private const int LongPressMs = 450;
    private const float MoveToleranceDip = 14f;

    private static readonly ConditionalWeakTable<Android.Views.View, AndroidTouchListener> AndroidListeners = new();

    private static bool AttachAndroid(View view, Action onTap, Action onLongPress)
    {
        if (view.Handler?.PlatformView is not Android.Views.View native)
            return false;

        if (AndroidListeners.TryGetValue(native, out var existing))
        {
            existing.Update(onTap, onLongPress);
            return true;
        }

        var listener = new AndroidTouchListener(onTap, onLongPress);
        native.Touch += listener.Handle;
        AndroidListeners.Add(native, listener);
        return true;
    }

    private static void DetachAndroid(View view)
    {
        if (view.Handler?.PlatformView is Android.Views.View native &&
            AndroidListeners.TryGetValue(native, out var listener))
        {
            native.Touch -= listener.Handle;
            AndroidListeners.Remove(native);
        }
    }

    /// <summary>Owns tap and long press on the lamp: returns handled so MAUI's gesture manager stays out.</summary>
    private sealed class AndroidTouchListener
    {
        private readonly Android.OS.Handler _handler = new(Android.OS.Looper.MainLooper!);
        private readonly float _tolerance;
        private Action? _onTap;
        private Action? _onLongPress;
        private bool _pressed;
        private bool _longPressed;
        private float _downX;
        private float _downY;

        public AndroidTouchListener(Action onTap, Action onLongPress)
        {
            _onTap = onTap;
            _onLongPress = onLongPress;
            float density = Android.App.Application.Context.Resources?.DisplayMetrics?.Density ?? 1f;
            _tolerance = MoveToleranceDip * density;
        }

        public void Update(Action onTap, Action onLongPress)
        {
            _onTap = onTap;
            _onLongPress = onLongPress;
        }

        public void Handle(object? sender, Android.Views.View.TouchEventArgs e)
        {
            var motion = e.Event;
            if (motion is null)
                return;

            switch (motion.ActionMasked)
            {
                case Android.Views.MotionEventActions.Down:
                    _pressed = true;
                    _longPressed = false;
                    _downX = motion.GetX();
                    _downY = motion.GetY();
                    _handler.PostDelayed(FireLongPress, LongPressMs);
                    e.Handled = true;
                    break;

                case Android.Views.MotionEventActions.Move:
                    if (_pressed &&
                        (Math.Abs(motion.GetX() - _downX) > _tolerance || Math.Abs(motion.GetY() - _downY) > _tolerance))
                    {
                        CancelPending();
                    }
                    break;

                case Android.Views.MotionEventActions.Up:
                    _handler.RemoveCallbacks(FireLongPress);
                    e.Handled = true;
                    if (_pressed && !_longPressed)
                        MainThread.BeginInvokeOnMainThread(() => _onTap?.Invoke());
                    _pressed = false;
                    break;

                case Android.Views.MotionEventActions.Cancel:
                    CancelPending();
                    e.Handled = true;
                    break;
            }
        }

        private void CancelPending()
        {
            _handler.RemoveCallbacks(FireLongPress);
            _pressed = false;
        }

        private void FireLongPress()
        {
            if (!_pressed || _longPressed)
                return;

            _longPressed = true;
            MainThread.BeginInvokeOnMainThread(() => _onLongPress?.Invoke());
        }
    }
#endif
}
