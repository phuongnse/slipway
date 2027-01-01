namespace Slipway.Model.Expressions;

/// <summary>Finds what belongs together in an expression: + and - first, then == and !=, then <c>not</c>, <c>and</c> and <c>or</c>.</summary>
internal sealed class Parser
{
    /// <summary>How many characters an expression has at most. That also bounds what it takes to answer one.</summary>
    public const int LongestText = 2000;

    /// <summary>How deep parentheses, those of functions too, and <c>not</c> can stand in each other.</summary>
    public const int Deepest = 32;

    private readonly Tokenizer _tokenizer;
    private Token _next;
    private int _depth;

    private Parser(string text)
    {
        _tokenizer = new Tokenizer(text);
        _next = _tokenizer.Next();
    }

    /// <exception cref="ExpressionException">It is no expression.</exception>
    public static Node Parse(string text)
    {
        if (text.Length > LongestText)
        {
            throw new ExpressionException(LongestText, $"An expression has at most {LongestText} characters.");
        }

        var parser = new Parser(text);
        var all = parser.Or();
        return parser._next.Kind == TokenKind.End ? all : throw parser.Unexpected();
    }

    private Node Or()
    {
        var left = And();
        while (_next.Kind == TokenKind.Or)
        {
            left = new PairNode(Take().At, Operator.Or, left, And());
        }

        return left;
    }

    private Node And()
    {
        var left = Not();
        while (_next.Kind == TokenKind.And)
        {
            left = new PairNode(Take().At, Operator.And, left, Not());
        }

        return left;
    }

    private Node Not() => _next.Kind == TokenKind.Not ? new NotNode(_next.At, Inside(Take(), Not)) : Comparison();

    private Node Comparison()
    {
        var left = Sum();
        return _next.Kind switch
        {
            TokenKind.Same => new PairNode(Take().At, Operator.Same, left, Sum()),
            TokenKind.Other => new PairNode(Take().At, Operator.Other, left, Sum()),
            _ => left,
        };
    }

    private Node Sum()
    {
        var left = Value();
        while (_next.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var sign = Take();
            left = new PairNode(sign.At, sign.Kind == TokenKind.Plus ? Operator.Plus : Operator.Minus, left, Value());
        }

        return left;
    }

    private Node Value()
    {
        var token = _next;
        switch (token.Kind)
        {
            case TokenKind.Text:
                Take();
                return new TextNode(token.At, token.Text);
            case TokenKind.Whole:
                Take();
                return new WholeNode(token.At, token.Whole);
            case TokenKind.Minus:
                Take();
                return _next.Kind == TokenKind.Whole ? new WholeNode(token.At, -Take().Whole) : throw Unexpected();
            case TokenKind.Nothing:
                Take();
                return new NothingNode(token.At);
            case TokenKind.Name:
                Take();
                return _next.Kind switch
                {
                    TokenKind.Open => new CallNode(token.At, token.Text, Inside(Take(), Given)),
                    TokenKind.Dot => Through(token),
                    _ => new FieldNode(token.At, token.Text),
                };
            case TokenKind.Open:
                var inner = Inside(Take(), Or);
                Take(TokenKind.Close, ")");
                return inner;
            default:
                throw Unexpected();
        }
    }

    private ThroughNode Through(Token reference)
    {
        Take();
        return _next.Kind == TokenKind.Name && Take() is var name ? new ThroughNode(reference.At, new Through(reference.Text, name.Text), name.At) : throw Unexpected();
    }

    /// <summary>Reads what a function is given, up to its ).</summary>
    private List<Node> Given()
    {
        var given = new List<Node>();
        while (_next.Kind != TokenKind.Close)
        {
            if (given.Count > 0)
            {
                Take(TokenKind.Comma, ", or )");
            }

            given.Add(Or());
        }

        Take();
        return given;
    }

    private T Inside<T>(Token opens, Func<T> read)
    {
        if (++_depth > Deepest)
        {
            throw new ExpressionException(opens.At, $"At most {Deepest} parentheses and \"not\" can stand in each other.");
        }

        var inner = read();
        _depth--;
        return inner;
    }

    private void Take(TokenKind kind, string written)
    {
        if (_next.Kind != kind)
        {
            throw new ExpressionException(_next.At, $"A {written} belongs here.");
        }

        Take();
    }

    private Token Take()
    {
        var token = _next;
        _next = _tokenizer.Next();
        return token;
    }

    private ExpressionException Unexpected() => _next.Kind == TokenKind.End
        ? new(_next.At, "Something is missing at the end.")
        : new(_next.At, $"\"{_tokenizer.Written(_next)}\" does not belong here.");
}
