namespace ROH.StandardModels.Character.Position
{
    public static class MovementLimits
    {
        // The client runs at 10 m/s. Bound the allowance for network jitter and idle time.
        public const float MaxSpeed = 12f;
        public const float MaxSampleSeconds = 0.5f;
        public const float MaxSampleDistance = MaxSpeed * MaxSampleSeconds;
    }
}
