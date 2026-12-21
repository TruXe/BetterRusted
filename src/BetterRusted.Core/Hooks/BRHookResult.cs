namespace BetterRusted.Hooks
{
    /// <summary>What a hook subscriber wants the game to do.</summary>
    public enum BRHookAction : byte
    {
        /// <summary>No opinion; the next subscriber runs and the game proceeds normally.</summary>
        Continue = 0,
        /// <summary>Stop dispatch and cancel the game action (cancellable hooks only).</summary>
        Cancel = 1,
        /// <summary>Stop dispatch and replace the game's result with <see cref="BRHookResult.Value"/> (hook-specific).</summary>
        Override = 2
    }

    /// <summary>Return value of a hook subscriber. Ignored for non-cancellable hooks.</summary>
    public readonly struct BRHookResult
    {
        private BRHookResult(BRHookAction action, object? value)
        {
            Action = action;
            Value = value;
        }

        /// <summary>Requested action.</summary>
        public BRHookAction Action { get; }

        /// <summary>Override value; meaning is documented per hook.</summary>
        public object? Value { get; }

        /// <summary>Let the game continue.</summary>
        public static BRHookResult Continue => default;

        /// <summary>Cancel the game action.</summary>
        public static BRHookResult Cancel => new BRHookResult(BRHookAction.Cancel, null);

        /// <summary>Replace the game's result with <paramref name="value"/>.</summary>
        public static BRHookResult Override(object? value) => new BRHookResult(BRHookAction.Override, value);

        /// <summary>True when the action is not <see cref="BRHookAction.Continue"/>.</summary>
        public bool StopsDispatch => Action != BRHookAction.Continue;
    }
}
