using System.Globalization;
using System.Text;

namespace Slipway.Model.Expressions;

internal enum TokenKind
{
    End,
    Text,
    Whole,
    Name,
    Nothing,
    Or,
    And,
    Not,
    Same,
    Other,
    Plus,
    Minus,
    Dot,
    Comma,
    Open,
    Close,
}

/// <param name="Text">A name as it is written, or what stands between the quotes of a text.</param>
internal readonly record struct Token(TokenKind Kind, int At, int Length, string Text = "", long Whole = 0);

/// <summary>Reads one word of an expression after the other, so that the first thing that is wrong is the one that is told.</summary>
internal sealed class Tokenizer(string text)
{
    private int _next;

    public Token Next()
    {
        while (_next < text.Length && text[_next] is ' ' or '\t' or '\r' or '\n')
        {
            _next++;
        }

        if (_next == text.Length)
        {
            return new Token(TokenKind.End, _next, 0);
        }

        var second = _next + 1 < text.Length ? text[_next + 1] : '\0';
        return text[_next] switch
        {
            '(' => Sign(TokenKind.Open, 1),
            ')' => Sign(TokenKind.Close, 1),
            '+' => Sign(TokenKind.Plus, 1),
            '-' => Sign(TokenKind.Minus, 1),
            '.' => Sign(TokenKind.Dot, 1),
            ',' => Sign(TokenKind.Comma, 1),
            '=' when second == '=' => Sign(TokenKind.Same, 2),
            '!' when second == '=' => Sign(TokenKind.Other, 2),
            '=' => throw new ExpressionException(_next, "Two things are compared with ==."),
            '!' => throw new ExpressionException(_next, "Write not, or != between two things."),
            '\'' => Text(),
            var first when char.IsAsciiDigit(first) => Whole(),
            var first when char.IsAsciiLetter(first) => Name(),
            _ => throw new ExpressionException(_next, "No expression has this character outside of a text."),
        };
    }

    public string Written(Token token) => text.Substring(token.At, token.Length);

    private Token Sign(TokenKind kind, int length)
    {
        var token = new Token(kind, _next, length);
        _next += length;
        return token;
    }

    private Token Name()
    {
        var name = Run(char.IsAsciiLetterOrDigit);
        var kind = name switch { "or" => TokenKind.Or, "and" => TokenKind.And, "not" => TokenKind.Not, "null" => TokenKind.Nothing, _ => TokenKind.Name };
        return new Token(kind, _next - name.Length, name.Length, name);
    }

    private Token Whole()
    {
        var digits = Run(char.IsAsciiDigit);
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var whole)
            ? new Token(TokenKind.Whole, _next - digits.Length, digits.Length, Whole: whole)
            : throw new ExpressionException(_next - digits.Length, "This number is too large.");
    }

    /// <summary>The next character and all after it that go on with the same.</summary>
    private string Run(Func<char, bool> goesOn)
    {
        var start = _next++;
        while (_next < text.Length && goesOn(text[_next]))
        {
            _next++;
        }

        return text[start.._next];
    }

    private Token Text()
    {
        var start = _next++;
        var value = new StringBuilder();
        while (_next < text.Length)
        {
            var one = text[_next++];
            if (one == '\'')
            {
                if (_next == text.Length || text[_next] != '\'')
                {
                    // As the texts of records are kept, or the same one written in another way would not be the same.
                    return new Token(TokenKind.Text, start, _next - start, value.ToString().Normalize());
                }

                _next++;
            }
            else if (char.IsControl(one))
            {
                throw new ExpressionException(_next - 1, "A text in an expression stands on one line, and has only characters that can be seen.");
            }

            value.Append(one);
        }

        throw new ExpressionException(start, "This text does not end. It stands between two ', and a ' inside it is written twice.");
    }
}
