using System.Text;
using System.Text.Json;

namespace Trex.Core.Memory;

/// <summary>Validates discarded JSON too, retaining only grammar/depth state and a UTF-8 decoder, never string tokens.</summary>
internal sealed class JsonStreamSyntax
{
    private enum Expect { Root, ObjectKeyOrEnd, ObjectKey, Colon, Value, ArrayValueOrEnd, CommaOrEnd }
    private sealed class Frame(bool array, Expect expect) { public bool Array { get; } = array; public Expect Next { get; set; } = expect; }
    private readonly Stack<Frame> _stack = new();
    private readonly Decoder _utf8 = new UTF8Encoding(false, true).GetDecoder();
    private readonly char[] _decoded = new char[65538]; // One input block plus a pending surrogate pair.
    private bool _rootDone, _string, _key, _escape;
    private int _hex, _number, _literalIndex;
    private string? _literal;

    public void ValidateEncoding(byte[] bytes, int count, bool final = false)
    {
        try { _utf8.GetChars(bytes, 0, count, _decoded, 0, final); }
        catch (DecoderFallbackException ex) { throw new JsonException("History contains invalid UTF-8.", ex); }
    }
    public void Push(byte value)
    {
        if (_string)
        {
            if (_hex > 0)
            {
                if (!(value is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F')) Invalid();
                _hex--; return;
            }
            if (_escape)
            {
                _escape = false;
                if (value == 'u') _hex = 4;
                else if (value is not ((byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t')) Invalid();
                return;
            }
            if (value < 32) Invalid();
            if (value == '\\') { _escape = true; return; }
            if (value == '"') { _string = false; if (_key) _stack.Peek().Next = Expect.Colon; }
            return;
        }
        if (_literal is not null)
        {
            if (value != _literal[_literalIndex++]) Invalid();
            if (_literalIndex == _literal.Length) _literal = null;
            return;
        }
        if (_number > 0)
        {
            var digit = value is >= (byte)'0' and <= (byte)'9';
            switch (_number)
            {
                case 1: if (!digit) Invalid(); _number = value == '0' ? 2 : 3; return; // sign
                case 2: if (digit) Invalid(); break; // zero
                case 3: if (digit) return; break; // integer
                case 4: if (!digit) Invalid(); _number = 5; return; // fraction requires a digit
                case 5: if (digit) return; break;
                case 6: if (value is (byte)'+' or (byte)'-') { _number = 7; return; } if (!digit) Invalid(); _number = 8; return;
                case 7: if (!digit) Invalid(); _number = 8; return;
                case 8: if (digit) return; break;
            }
            if (value == '.' && _number is 2 or 3) { _number = 4; return; }
            if (value is (byte)'e' or (byte)'E' && _number is 2 or 3 or 5) { _number = 6; return; }
            _number = 0; // A delimiter is processed again as structural syntax below.
        }
        if (value is 9 or 10 or 13 or 32) return;
        if (_stack.Count == 0)
        {
            if (_rootDone) Invalid();
            StartValue(value); return;
        }
        var frame = _stack.Peek();
        switch (frame.Next)
        {
            case Expect.ObjectKeyOrEnd when value == '}': End(false); return;
            case Expect.ObjectKeyOrEnd:
            case Expect.ObjectKey:
                if (value != '"') Invalid(); _string = true; _key = true; return;
            case Expect.Colon:
                if (value != ':') Invalid(); frame.Next = Expect.Value; return;
            case Expect.ArrayValueOrEnd when value == ']': End(true); return;
            case Expect.ArrayValueOrEnd:
            case Expect.Value: StartValue(value); return;
            case Expect.CommaOrEnd:
                if (value == (frame.Array ? ']' : '}')) { End(frame.Array); return; }
                if (value != ',') Invalid(); frame.Next = frame.Array ? Expect.Value : Expect.ObjectKey; return;
            default: Invalid(); return;
        }
    }
    private void StartValue(byte value)
    {
        if (_stack.Count == 0) _rootDone = true; else _stack.Peek().Next = Expect.CommaOrEnd;
        if (value is (byte)'{' or (byte)'[')
        {
            if (_stack.Count >= 64) throw new JsonException("History nesting exceeds 64 levels.");
            _stack.Push(new(value == '[', value == '[' ? Expect.ArrayValueOrEnd : Expect.ObjectKeyOrEnd)); return;
        }
        if (value == '"') { _string = true; _key = false; return; }
        if (value is (byte)'t' or (byte)'f' or (byte)'n') { _literal = value == 't' ? "true" : value == 'f' ? "false" : "null"; _literalIndex = 1; return; }
        if (value == '-') { _number = 1; return; }
        if (value is >= (byte)'0' and <= (byte)'9') { _number = value == '0' ? 2 : 3; return; }
        Invalid();
    }
    private void End(bool array)
    {
        if (_stack.Count == 0 || _stack.Peek().Array != array) Invalid();
        _stack.Pop();
    }
    public void Finish()
    {
        ValidateEncoding([], 0, final: true);
        if (!_rootDone || _stack.Count != 0 || _string || _escape || _hex > 0 || _literal is not null || _number is 1 or 4 or 6 or 7) Invalid();
    }
    private static void Invalid() => throw new JsonException("Malformed history JSON; excluded entries must still have valid syntax.");
}
