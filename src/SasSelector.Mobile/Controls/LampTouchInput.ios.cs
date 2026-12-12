#if IOS || MACCATALYST
using System.Runtime.CompilerServices;

namespace SasSelector.Mobile.Controls;

internal static partial class LampTouchInput
{
    private static readonly ConditionalWeakTable<UIKit.UIView, IosLongPress> IosListeners = new();

    /// <summary>Adds a UIKit long press recognizer and keeps the MAUI tap (UIKit cancels it).</summary>
    private static bool AttachIos(View view, Action onLongPress)
    {
        if (view.Handler?.PlatformView is not UIKit.UIView native)
            return false;

        if (IosListeners.TryGetValue(native, out var existing))
        {
            existing.Update(onLongPress);
            return false;
        }

        void OnIosLongPress(UIKit.UILongPressGestureRecognizer recognizer)
        {
            if (recognizer.State == UIKit.UIGestureRecognizerState.Began &&
                IosListeners.TryGetValue(native, out var current))
            {
                current.Invoke();
            }
        }

        var lp = new UIKit.UILongPressGestureRecognizer(OnIosLongPress)
        {
            MinimumPressDuration = 0.45
        };

        native.AddGestureRecognizer(lp);
        IosListeners.Add(native, new IosLongPress(lp, onLongPress));
        return false;
    }

    private static void DetachIos(View view)
    {
        if (view.Handler?.PlatformView is UIKit.UIView native && IosListeners.TryGetValue(native, out var state))
        {
            native.RemoveGestureRecognizer(state.Recognizer);
            IosListeners.Remove(native);
        }
    }

    private sealed class IosLongPress
    {
        private Action _onLongPress;

        public IosLongPress(UIKit.UILongPressGestureRecognizer recognizer, Action onLongPress)
        {
            Recognizer = recognizer;
            _onLongPress = onLongPress;
        }

        public UIKit.UILongPressGestureRecognizer Recognizer { get; }

        public void Update(Action onLongPress) => _onLongPress = onLongPress;

        public void Invoke()
        {
            try
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            }
            catch
            {
            }

            MainThread.BeginInvokeOnMainThread(() => _onLongPress?.Invoke());
        }
    }
}
#endif
