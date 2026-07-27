namespace RadioRelay.Client.AudioEngineNs
{
    internal static class RadioReceiveMute
    {
        public static bool ShouldMuteReceivedAudio(bool localTransmitting) => localTransmitting;

        /// <summary>
        /// Whether a radio has nothing audible to mix. Volume decides only this;
        /// whether a radio works at all is its power switch.
        /// </summary>
        public static bool IsReceiveDisabled(float volume) => volume <= 0f;
    }
}
