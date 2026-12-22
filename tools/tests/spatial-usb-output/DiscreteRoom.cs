using System.Numerics;
using WPods.Audio;

// Offline 48 kHz lab renderer. Preserve the individual channels until each
// directional source has been convolved. No Windows endpoint is ever opened.
internal sealed class DiscreteRoom
{
    private const int BlendFrames = 128;
    private readonly SpatialStereo.SpeakerPair _front = new(), _center = new(), _rearOrSide = new();
    private readonly SpatialStereo.SpeakerPair? _side;
    private readonly float _surroundAngle;
    private readonly int _channels;
    private readonly float[] _bass;
    private float _lfe1, _lfe2, _gain = 1;
    private int _write, _blend;
    private float _yaw, _requestedYaw;

    public DiscreteRoom(Layout layout, float yaw = 0)
    {
        _channels = layout.Channels();
        _bass = new float[_channels];
        _surroundAngle = layout switch { Layout.Rear51 => 130, Layout.Side51 => 100, _ => 145 };
        if (layout == Layout.Surround71) _side = new();
        Face(yaw);
        Orient();
    }

    // Render thread only. An incoming pose during a short crossfade is coalesced
    // with subsequent poses, never restarting the fade in the middle of a packet.
    public void Face(float yaw)
    {
        if (!float.IsFinite(yaw)) throw new ArgumentOutOfRangeException(nameof(yaw));
        _requestedYaw = MathF.IEEERemainder(yaw, 360);
    }

    private void Orient()
    {
        _yaw = _requestedYaw;
        var pose = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -_yaw * (MathF.PI / 180));
        _front.Orient(pose, 30, 0);
        _center.Orient(pose, 0, 0);
        _rearOrSide.Orient(pose, _surroundAngle, 0);
        _side?.Orient(pose, 90, 0);
    }

    private float FullRange(int channel, short sample)
    {
        // Same low-frequency shelf as SpatialStereo for the diffuse-field HRIRs.
        float value = sample / 32768f;
        _bass[channel] += .00847232f * (value - _bass[channel]);
        return value + 2 * _bass[channel];
    }

    public void Process(short[][] lanes, Span<float> stereo)
    {
        if (lanes.Length != _channels || (stereo.Length & 1) != 0)
            throw new InvalidDataException("Wrong input channel count or incomplete output frame.");
        foreach (short[] lane in lanes)
            if (lane.Length != stereo.Length / 2)
                throw new InvalidDataException("Input and output frame counts differ.");

        for (int i = 0; i < stereo.Length / 2; i++)
        {
            if (_blend == 0 && _yaw != _requestedYaw)
            {
                Orient();
                _blend = BlendFrames;
            }
            float blend = _blend == 0 ? 1 : 1 - --_blend / (float)BlendFrames;
            Vector2 pair = _front.Render(FullRange(0, lanes[0][i]), FullRange(1, lanes[1][i]), _write, blend);
            pair += _center.Render(FullRange(2, lanes[2][i]), 0, _write, blend);
            pair += _rearOrSide.Render(FullRange(4, lanes[4][i]), FullRange(5, lanes[5][i]), _write, blend);
            if (_side != null)
                pair += _side.Render(FullRange(6, lanes[6][i]), FullRange(7, lanes[7][i]), _write, blend);

            // Two 120 Hz poles on the non-directional LFE bus. Share the final
            // peak gain between ears so loud input cannot move a source.
            _lfe1 += .01558524f * (lanes[3][i] / 32768f - _lfe1);
            _lfe2 += .01558524f * (_lfe1 - _lfe2);
            pair = (pair + new Vector2(.5f * _lfe2)) * .35f;
            float peak = MathF.Max(MathF.Abs(pair.X), MathF.Abs(pair.Y));
            _gain += (1 - _gain) * .00035f;
            if (peak * _gain > .99f) _gain = .99f / peak;
            stereo[2*i] = pair.X * _gain;
            stereo[2*i+1] = pair.Y * _gain;
            _write = (_write + 1) & (SpatialStereo.Ring - 1);
        }
    }
}
