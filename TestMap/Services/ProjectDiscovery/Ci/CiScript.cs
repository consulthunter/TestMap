using System.Text;

namespace TestMap.Services.ProjectDiscovery.Ci;

internal enum CiShell
{
    Bash,
    PowerShell,
    Cmd
}

/// <param name="Line">The line of the script, from 0.</param>
/// <param name="InBlock">It stands in a loop, a condition or a function, so it isn't certain how it runs.</param>
internal sealed record CiScriptCommand(int Line, IReadOnlyList<string> Words, bool InBlock);

/// <summary>
/// Splits the script of a step into commands and words, the way its shell would. It only reads. What it can't be
/// sure of becomes <see cref="CiText.Unknown"/> in the word.
/// </summary>
internal sealed class CiScript(string text, CiShell shell, IDictionary<string, string> variables)
{
    private static readonly HashSet<string> Openers = ["if", "for", "while", "until", "case", "select"];
    private static readonly HashSet<string> Closers = ["fi", "done", "esac"];
    private static readonly HashSet<string> Joiners = ["then", "do", "else", "elif"];

    private readonly string _text = text.Replace("\r\n", "\n");
    private readonly StringBuilder _word = new();
    private readonly List<string> _words = [];
    private bool _inWord;
    private bool _dropWord;
    private int _depth;
    private int _brackets;

    /// <summary>The next command runs only when a check holds, or when the one before it fails.</summary>
    private bool _isGuarded;

    private int _position;
    private int _line;
    private int _commandLine;

    /// <summary>Read one by one: a caller may set a variable before it asks for the next command.</summary>
    public IEnumerable<CiScriptCommand> Commands()
    {
        while (_position < _text.Length)
        {
            var c = _text[_position];
            var next = _position + 1 < _text.Length ? _text[_position + 1] : '\0';

            if (c == '\n')
            {
                if (End() is { } command) yield return command;
                _isGuarded = false;
                _line++;
                _position++;
            }
            else if (IsEscape(c))
            {
                Escape(next);
            }
            else if (c is ' ' or '\t')
            {
                EndWord();
                _position++;
            }
            else if (c == '#' && !_inWord && shell != CiShell.Cmd)
            {
                while (_position < _text.Length && _text[_position] != '\n') _position++;
            }
            else if (c == '"' || (c == '\'' && shell != CiShell.Cmd))
            {
                Quoted(c);
            }
            else if (c == '$' && shell != CiShell.Cmd)
            {
                Variable(false);
            }
            else if (c == '`')
            {
                SkipTo('`');
                Add(CiText.Unknown);
            }
            else if (c == '%' && shell == CiShell.Cmd)
            {
                SkipTo('%');
                Add(CiText.Unknown);
            }
            else if (c == '<' && next == '<' || c == '@' && next is ('"' or '\'') && shell == CiShell.PowerShell)
            {
                // A text over several lines follows. What comes after it can't be told apart from it.
                _depth += 1000;
                _position += 2;
            }
            else if (c is '>' or '<')
            {
                Redirect();
            }
            else if (c == '&' && next != '&' && !_inWord && _words.Count == 0)
            {
                _position++; // PowerShell's sign for "run this"
            }
            else if (c is ';' or '|' or '&' or '(' or ')' || (c is '{' or '}' && (shell == CiShell.PowerShell || !_inWord)))
            {
                var command = End();
                if (command != null) yield return command;
                if (c is '(' or '{') _brackets++;
                // A ")" alone belongs to a "case" in Bash.
                if (c is (')' or '}') && _brackets > 0) _brackets--;
                var isPair = next == c && c is ('|' or '&');
                _isGuarded = isPair && (c == '|' || command?.InBlock == true ||
                                        command?.Words[0] is "[" or "[[" or "test");
                _position += isPair ? 2 : 1;
            }
            else
            {
                Add(c);
                _position++;
            }
        }

        if (End() is { } last) yield return last;
    }

    private bool IsEscape(char c)
    {
        return c == shell switch { CiShell.Bash => '\\', CiShell.PowerShell => '`', _ => '^' };
    }

    private void Escape(char next)
    {
        _position += 2;
        if (next == '\n')
        {
            _line++;
            return;
        }

        if (next != '\0') Add(next);
    }

    private void Quoted(char quote)
    {
        _inWord = true;
        if (_words.Count == 0 && _word.Length == 0) _commandLine = _line;
        _position++;
        while (_position < _text.Length && _text[_position] != quote)
        {
            var c = _text[_position];
            if (c == '\n') _line++;
            if (quote == '"' && c == '$' && shell != CiShell.Cmd)
            {
                Variable(true);
                continue;
            }

            if (quote == '"' && IsEscape(c) && _position + 1 < _text.Length &&
                (shell != CiShell.Bash || "$`\"\\\n".Contains(_text[_position + 1])))
            {
                Escape(_text[_position + 1]);
                continue;
            }

            if (quote == '"' && (c == '`' || (c == '%' && shell == CiShell.Cmd))) c = CiText.Unknown;
            _word.Append(c);
            _position++;
        }

        _position++;
    }

    private void Variable(bool quoted)
    {
        _position++;
        var next = _position < _text.Length ? _text[_position] : '\0';
        string? name = null;
        if (next == '(')
        {
            var depth = 0;
            do
            {
                if (_text[_position] == '(') depth++;
                if (_text[_position] == ')') depth--;
                if (_text[_position] == '\n') _line++;
                _position++;
            } while (depth > 0 && _position < _text.Length);
        }
        else if (next == '{')
        {
            var end = _text.IndexOf('}', _position);
            if (end < 0) end = _text.Length;
            name = _text[(_position + 1)..end];
            _position = end + 1;
        }
        else
        {
            var start = _position;
            while (_position < _text.Length &&
                   (char.IsAsciiLetterOrDigit(_text[_position]) || _text[_position] == '_' ||
                    (_text[_position] == ':' && shell == CiShell.PowerShell))) _position++;
            name = _text[start.._position];
        }

        if (shell == CiShell.PowerShell)
            name = name?.StartsWith("env:", StringComparison.OrdinalIgnoreCase) == true ? name[4..] : null;

        var value = name != null && variables.TryGetValue(name, out var known) ? known : CiText.Unknown.ToString();
        // Without quotes, Bash splits a value at its spaces.
        if (!quoted && value.Any(char.IsWhiteSpace)) value = CiText.Unknown.ToString();
        if (value.Length == 0 && !quoted) return;
        foreach (var c in value) Add(c);
    }

    private void SkipTo(char end)
    {
        do
        {
            if (_text[_position] == '\n') _line++;
            _position++;
        } while (_position < _text.Length && _text[_position] != end);

        _position++;
    }

    /// <summary>Leaves out where the output goes, such as <c>2>&amp;1</c> or <c>> log.txt</c>.</summary>
    private void Redirect()
    {
        if (_word.ToString().All(char.IsAsciiDigit))
        {
            _word.Clear();
            _inWord = false;
        }

        EndWord();
        while (_position < _text.Length && _text[_position] is '>' or '<') _position++;
        if (_position < _text.Length && _text[_position] == '&')
        {
            _position++;
            while (_position < _text.Length && char.IsAsciiDigit(_text[_position])) _position++;
            return;
        }

        _dropWord = true;
    }

    private void Add(char c)
    {
        if (!_inWord && _words.Count == 0) _commandLine = _line;
        _inWord = true;
        _word.Append(c);
    }

    private void EndWord()
    {
        if (!_inWord) return;
        var word = _word.ToString();
        _word.Clear();
        _inWord = false;
        if (_dropWord)
        {
            _dropWord = false;
            return;
        }

        if (_words.Count == 0 && shell == CiShell.Bash)
        {
            if (Openers.Contains(word)) _depth++;
            if (Closers.Contains(word)) _depth--;
            if (Joiners.Contains(word)) return;
        }

        _words.Add(word);
    }

    private CiScriptCommand? End()
    {
        EndWord();
        _dropWord = false;
        if (_words.Count == 0) return null;
        var command = new CiScriptCommand(_commandLine, _words.ToList(), _depth > 0 || _brackets > 0 || _isGuarded);
        _words.Clear();
        return command;
    }
}
