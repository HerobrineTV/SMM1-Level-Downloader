namespace SMMDownloader.LocalServer.Nex;

/// <summary>RC4 stream cipher. PRUDP keeps one running state per direction; Kerberos resets it per message.</summary>
internal sealed class Rc4
{
    private readonly byte[] _state = new byte[256];
    private readonly bool _resetAfterUse;
    private byte[] _key = [];
    private int _x;
    private int _y;

    public Rc4(byte[] key, bool resetAfterUse = false)
    {
        _resetAfterUse = resetAfterUse;
        SetKey(key);
    }

    public void SetKey(byte[] key)
    {
        _key = (byte[])key.Clone();
        Reset();
    }

    private void Reset()
    {
        for (var i = 0; i < 256; i++) _state[i] = (byte)i;
        _x = _y = 0;
        var p = 0;
        for (var i = 0; i < 256; i++)
        {
            p = (p + _state[i] + _key[i % _key.Length]) & 0xFF;
            (_state[i], _state[p]) = (_state[p], _state[i]);
        }
    }

    public byte[] Crypt(ReadOnlySpan<byte> data)
    {
        var output = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            _x = (_x + 1) & 0xFF;
            _y = (_y + _state[_x]) & 0xFF;
            (_state[_x], _state[_y]) = (_state[_y], _state[_x]);
            output[i] = (byte)(data[i] ^ _state[(_state[_x] + _state[_y]) & 0xFF]);
        }
        if (_resetAfterUse) Reset();
        return output;
    }
}
