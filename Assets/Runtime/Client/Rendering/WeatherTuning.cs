namespace Game.Client.Rendering
{
    /// <summary>
    /// Adjustments laid over every kind of weather: the test environment's sliders. 1 (and an offset of 0) leaves each
    /// weather as its preset has it.
    /// </summary>
    public struct WeatherTuning
    {
        public float WindScale;            // scales the wind strength near the ground
        public float Gustiness;            // scales how much the gusts swell and drop
        public float CloudSpeedScale;      // scales how fast the cloud decks move
        public float CloudBaseOffset;      // m added to the height of every cloud deck
        public float Darkness;             // 0 = dark weather is as bright as clear, 1 = the presets, 2 = twice as dark
        public float RainDensity;          // scales the number of raindrops or snowflakes
        public float RainOpacity;          // scales how strongly they show
        public float RainStreak;           // scales the length of rain streaks
        public float ParticulateDensity;   // scales the number of blown particles
        public float ParticulateSize;      // scales their size

        public static WeatherTuning Default => new()
        {
            WindScale = 1f, Gustiness = 1f, CloudSpeedScale = 1f, CloudBaseOffset = 0f, Darkness = 1f,
            RainDensity = 1f, RainOpacity = 1f, RainStreak = 1f, ParticulateDensity = 1f, ParticulateSize = 1f
        };
    }
}
