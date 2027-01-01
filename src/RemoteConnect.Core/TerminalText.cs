using System.Text;

namespace RemoteConnect.Core;

/// <summary>
/// Convierte lo que envía un servidor a la consola en texto sin colores ni movimientos del cursor, línea a línea. Lo que
/// dibujan los programas a pantalla completa (un editor, por ejemplo) se descarta.
/// </summary>
public sealed class TerminalText
{
    private const int MaxLine = 100_000;
    private const int MaxSequence = 4096;

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _line = new();
    private readonly StringBuilder _sequence = new();
    private State _state;
    private int _position;
    private bool _fullScreen;

    private enum State
    {
        Text,
        Escape,
        /// <summary>Tras <c>ESC [</c>.</summary>
        Control,
        /// <summary>Tras <c>ESC ]</c> y similares: un texto para el terminal, como el título.</summary>
        String,
        StringEscape,
        /// <summary>Queda un carácter por saltar.</summary>
        Skip,
    }

    /// <returns>Las líneas que se han completado, cada una con su salto.</returns>
    public string Append(ReadOnlySpan<byte> data)
    {
        var chars = new char[data.Length + 1];
        var count = _decoder.GetChars(data, chars, flush: false);
        var output = new StringBuilder();
        foreach (var c in chars.AsSpan(0, count))
            Process(c, output);
        return output.ToString();
    }

    /// <summary>La última línea, aunque no haya terminado.</summary>
    public string Flush()
    {
        var output = new StringBuilder();
        if (_line.Length > 0)
            EndLine(output);
        return output.ToString();
    }

    private void Process(char c, StringBuilder output)
    {
        switch (_state)
        {
            case State.Text:
                ProcessText(c, output);
                break;
            case State.Escape:
                _sequence.Clear();
                _state = c switch
                {
                    '[' => State.Control,
                    ']' or 'P' or '_' or '^' or 'X' => State.String,
                    '(' or ')' or '*' or '+' or '#' or '%' or ' ' => State.Skip,
                    _ => State.Text,
                };
                break;
            case State.Control:
                if (c is >= '@' and <= '~')
                {
                    _state = State.Text;
                    ProcessControl(c, _sequence.ToString());
                }
                else if (c < ' ' || _sequence.Append(c).Length > MaxSequence)
                {
                    _state = State.Text;
                }

                break;
            case State.String:
                if (c == '\a')
                    _state = State.Text;
                else if (c == '\e')
                    _state = State.StringEscape;
                break;
            case State.StringEscape:
                _state = c == '\\' ? State.Text : State.String;
                break;
            case State.Skip:
                _state = State.Text;
                break;
        }
    }

    private void ProcessText(char c, StringBuilder output)
    {
        if (_fullScreen && c != '\e')
            return;
        switch (c)
        {
            case '\e':
                _state = State.Escape;
                break;
            case '\n':
                EndLine(output);
                break;
            case '\r':
                _position = 0;
                break;
            case '\b':
                _position = Math.Max(0, _position - 1);
                break;
            case '\t':
                do
                    Write(' ');
                while (_position % 8 != 0 && _position < MaxLine);
                break;
            case >= ' ' and not '\x7f':
                Write(c);
                break;
        }
    }

    private void Write(char c)
    {
        if (_position >= MaxLine)
            return;
        if (_line.Length < _position)
            _line.Append(' ', _position - _line.Length);
        if (_position < _line.Length)
            _line[_position] = c;
        else
            _line.Append(c);
        _position++;
    }

    /// <summary>Solo lo que usa la línea de órdenes para dejar escribir en ella.</summary>
    private void ProcessControl(char command, string parameters)
    {
        if (parameters is "?1049" or "?1047" or "?47" && command is 'h' or 'l')
        {
            _fullScreen = command == 'h';
            return;
        }

        if (_fullScreen)
            return;
        var given = int.TryParse(parameters, out var number);
        var count = Math.Clamp(given ? number : 1, 1, MaxLine);
        switch (command)
        {
            case 'C':
                _position = Math.Min(_position + count, MaxLine);
                break;
            case 'D':
                _position = Math.Max(0, _position - count);
                break;
            case 'G':
                _position = count - 1;
                break;
            case 'K' when number == 0 && _position < _line.Length:
                _line.Length = _position;
                break;
            case 'K' when number == 2:
                _line.Clear();
                break;
            case 'P' when _position < _line.Length:
                _line.Remove(_position, Math.Min(count, _line.Length - _position));
                break;
            case '@' when _position < _line.Length && _line.Length + count <= MaxLine:
                _line.Insert(_position, " ", count);
                break;
        }
    }

    private void EndLine(StringBuilder output)
    {
        output.Append(_line.ToString().TrimEnd()).Append(Environment.NewLine);
        _line.Clear();
        _position = 0;
    }
}
