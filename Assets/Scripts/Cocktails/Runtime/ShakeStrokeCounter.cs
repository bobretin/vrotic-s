using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Counts the strokes of a shaking motion: one stroke is a fast movement that is followed by a fast movement
    /// the other way. Pure logic without scene access, so it can be tested on its own.
    /// Steady movement (carrying the shaker, holding it still) never counts.
    /// </summary>
    public struct ShakeStrokeCounter
    {
        private Vector3 direction;
        private float peakSpeed;
        private float lastStrokeTime;
        private bool hasStroke;

        public void Reset()
        {
            hasStroke = false;
            peakSpeed = 0f;
            direction = default;
            lastStrokeTime = float.NegativeInfinity;
        }

        /// <summary>Feed the (smoothed) velocity every frame. Returns true when a stroke has just been completed.</summary>
        /// <param name="minSpeed">Speed (m/s) a stroke must reach to count.</param>
        /// <param name="cooldown">Shortest time between two counted strokes, filters hand jitter.</param>
        public bool Step(Vector3 velocity, float time, float minSpeed, float cooldown)
        {
            float speed = velocity.magnitude;

            if (!hasStroke)
            {
                if (speed < minSpeed) return false;
                direction = velocity / speed;
                peakSpeed = speed;
                hasStroke = true;
                return false;
            }

            float along = Vector3.Dot(velocity, direction);
            if (along >= 0f)
            {
                if (along > peakSpeed) peakSpeed = along;
                return false;
            }

            // Moving against the current stroke: a stroke is complete when this is fast and the last one was too.
            if (-along < minSpeed * 0.6f || peakSpeed < minSpeed || time - lastStrokeTime < cooldown) return false;

            direction = velocity / speed;
            peakSpeed = speed;
            lastStrokeTime = time;
            return true;
        }
    }
}
