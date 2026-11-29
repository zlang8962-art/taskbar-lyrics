using System;
using System.Diagnostics;

namespace TaskbarLyrics
{
    sealed class PlaybackClock
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        DateTimeOffset minimumStamp, stamp;
        double anchorSeconds, anchorTick, duration, rate, reportedPosition;
        bool playing;

        public bool Ready { get; private set; }

        public void Reset(DateTimeOffset previousTrackStamp)
        {
            Ready = false;
            stamp = DateTimeOffset.MinValue;
            minimumStamp = previousTrackStamp;
        }

        public void Update(DateTimeOffset updated, double position, double length, bool running, double playbackRate)
        {
            if (updated <= minimumStamp || updated < stamp || position < 0 || (length > 0 && position > length + 2))
                return;

            var tick = clock.Elapsed.TotalSeconds;
            var wallAge = Math.Max(0, (DateTimeOffset.UtcNow - updated).TotalSeconds);
            if (length <= 0 && wallAge > 1800) return;
            if (!Ready || updated > stamp)
            {
                if (length > 0 && running && position + wallAge * playbackRate > length + 2) return;
                anchorSeconds = position + (running ? wallAge * playbackRate : 0);
            }
            else if (Math.Abs(position - reportedPosition) >= 0.05)
            {
                anchorSeconds = position;
            }
            else if (running != playing || playbackRate != rate)
            {
                anchorSeconds = At(tick);
            }
            else
            {
                duration = length;
                return;
            }

            anchorTick = tick;
            stamp = updated;
            reportedPosition = position;
            duration = length;
            rate = playbackRate;
            playing = running;
            Ready = true;
        }

        public double Position { get { return At(clock.Elapsed.TotalSeconds); } }

        double At(double tick)
        {
            var position = Math.Max(0, anchorSeconds + (playing ? (tick - anchorTick) * rate : 0));
            return duration > 0 ? Math.Min(position, duration) : position;
        }
    }
}
