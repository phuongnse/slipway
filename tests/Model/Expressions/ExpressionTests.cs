using Slipway.Model;
using Slipway.Model.Expressions;

namespace Slipway.Tests.Model.Expressions;

public sealed class ExpressionTests
{
    private static readonly Guid _me = Guid.NewGuid();

    private static readonly Field[] _fields =
    [
        Of("status", FieldType.Choice) with { Required = true, Choices = Choices("submitted", "proposed", "rejected") },
        Of("result", FieldType.Choice) with { Choices = Choices("proposed", "rejected") },
        Of("direction", FieldType.Choice) with { Choices = Choices("import", "export") },
        Of("note", FieldType.Text) with { MaxLength = 20 },
        Of("code", FieldType.Text) with { Required = true, MaxLength = 5 },
        Of("story", FieldType.Text) with { Multiline = true, MaxLength = 20 },
        Of("days", FieldType.Integer) with { Min = -10, Max = 90 },
        Of("weeks", FieldType.Integer) with { Required = true, Min = 1, Max = 9 },
        Of("company", FieldType.Reference) with { To = "company" },
        Of("holder", FieldType.Reference) with { To = "company" },
        Of("product", FieldType.Reference) with { To = "product" },
        Of("assessedBy", FieldType.Person),
    ];

    /// <summary>A record that is submitted, with "It's" as its note, 7 days, no weeks, and me as the one who assessed it.</summary>
    private static readonly Dictionary<string, object?> _values = new()
    {
        ["status"] = "submitted",
        ["result"] = null,
        ["note"] = "It's",
        ["code"] = "A",
        ["story"] = null,
        ["days"] = 7L,
        ["weeks"] = null,
        ["assessedBy"] = _me,
    };

    [Theory]
    [InlineData("status == 'submitted'", true)]
    [InlineData("status != 'submitted'", false)]
    [InlineData("'submitted'==status", true)]
    [InlineData("\tstatus\r\n==  'submitted' ", true)]
    [InlineData("note == 'It''s'", true)]
    [InlineData("note == 'it''s'", false)]
    [InlineData("days == 7 and days != -7", true)]
    [InlineData("assessedBy == currentUser()", true)]
    // Nothing is the same as nothing only.
    [InlineData("result == 'proposed'", false)]
    [InlineData("result != 'proposed'", true)]
    [InlineData("result == status", false)]
    [InlineData("story == story", true)]
    [InlineData("weeks != days", true)]
    // First not, then and, then or.
    [InlineData("status == 'submitted' or status == 'proposed' and days == 1", true)]
    [InlineData("(status == 'submitted' or status == 'proposed') and days == 1", false)]
    [InlineData("not days == 1 and days == 7", true)]
    [InlineData("not (days == 7 or days == 1)", false)]
    [InlineData("not not days == 7", true)]
    [InlineData("(days == 7) != (days == 1)", true)]
    public void A_condition_is_answered_from_the_record_and_who_asks(string text, bool expected) =>
        Assert.Equal(expected, Expression.Condition(text, _fields).IsTrue(_values, _me));

    [Fact]
    public void Somebody_else_is_not_the_one_who_assessed()
    {
        var other = Expression.Condition("assessedBy != currentUser()", _fields);

        Assert.Equal((false, true), (other.IsTrue(_values, _me), other.IsTrue(_values, Guid.NewGuid())));
    }

    /// <summary>A text, and the character at which it is wrong, from 0.</summary>
    [Theory]
    [InlineData("", 0)]
    [InlineData("   ", 3)]
    [InlineData("status = 'submitted'", 7)]
    [InlineData("status ! 'submitted'", 7)]
    [InlineData("status == 'submitted", 10)]
    [InlineData("status == 'sub\nmitted'", 14)]
    [InlineData("status ==", 9)]
    [InlineData("== 'submitted'", 0)]
    [InlineData("status == 'submitted' days", 22)]
    [InlineData("status == 'submitted' and", 25)]
    [InlineData("status == 'submitted' AND days == 7", 22)]
    [InlineData("(status == 'submitted'", 22)]
    [InlineData("status == 'submitted')", 21)]
    [InlineData("()", 1)]
    [InlineData("days == 7 == 7", 10)]
    [InlineData("days == 99999999999999999999", 8)]
    [InlineData("days == 7.5", 9)]
    [InlineData("days > 7", 5)]
    [InlineData("assessedBy == currentUser(7)", 26)]
    [InlineData("programme.days == 7", 9)]
    [InlineData("café == 7", 3)]
    public void What_is_no_expression_is_told_at_the_character_where_it_stops_being_one(string text, int at) =>
        Assert.Equal((at, ProblemCode.Value), Refused(() => Expression.Condition(text, _fields)));

    [Theory]
    [InlineData("state == 'submitted'", 0, ProblemCode.Unknown)]
    [InlineData("Status == 'submitted'", 0, ProblemCode.Unknown)]
    [InlineData("status == submitted", 10, ProblemCode.Unknown)]
    [InlineData("status == 'submited'", 10, ProblemCode.Unknown)]
    [InlineData("'submited' != status", 0, ProblemCode.Unknown)]
    [InlineData("assessedBy == today()", 14, ProblemCode.Unknown)]
    // These are never the same, whatever the record has.
    [InlineData("days == '7'", 5, ProblemCode.Value)]
    [InlineData("status == note", 7, ProblemCode.Value)]
    [InlineData("status == direction", 7, ProblemCode.Value)]
    [InlineData("company == product", 8, ProblemCode.Value)]
    [InlineData("company == currentUser()", 8, ProblemCode.Value)]
    // And these are no conditions.
    [InlineData("status", 0, ProblemCode.Value)]
    [InlineData("'submitted'", 0, ProblemCode.Value)]
    [InlineData("not status", 4, ProblemCode.Value)]
    [InlineData("days == 7 or days", 13, ProblemCode.Value)]
    public void A_condition_that_cannot_be_right_is_refused(string text, int at, ProblemCode code) =>
        Assert.Equal((at, code), Refused(() => Expression.Condition(text, _fields)));

    [Theory]
    [InlineData("status", "'proposed'", "proposed")]
    [InlineData("result", "'rejected'", "rejected")]
    [InlineData("note", "code", "A")]
    [InlineData("note", "'It''s'", "It's")]
    [InlineData("story", "note", "It's")]
    [InlineData("days", "-10", -10L)]
    [InlineData("days", "weeks", null)]
    public void A_value_is_what_the_expression_or_the_record_has(string to, string text, object? expected) =>
        Assert.Equal(expected, Expression.Value(text, _fields, Field(to)).ValueOf(_values, _me));

    [Fact]
    public void A_value_can_be_who_runs_it() => Assert.Equal(_me, Expression.Value("currentUser()", _fields, Field("assessedBy")).ValueOf(_values, _me));

    [Theory]
    [InlineData("status", "'issued'", ProblemCode.Unknown)]
    [InlineData("status", "result", ProblemCode.Value)] // It can be empty.
    [InlineData("result", "status", ProblemCode.Value)] // It can be "submitted".
    [InlineData("result", "note", ProblemCode.Value)]
    [InlineData("note", "status", ProblemCode.Value)]
    [InlineData("note", "7", ProblemCode.Value)]
    [InlineData("note", "' '", ProblemCode.Value)]
    [InlineData("note", "' a'", ProblemCode.Value)]
    [InlineData("note", "story", ProblemCode.Value)]
    [InlineData("note", "'This is longer than it can be'", ProblemCode.Value)]
    [InlineData("code", "note", ProblemCode.Value)]
    [InlineData("days", "91", ProblemCode.Value)]
    [InlineData("days", "status == 'submitted'", ProblemCode.Value)]
    [InlineData("weeks", "days", ProblemCode.Value)]
    [InlineData("company", "product", ProblemCode.Value)]
    [InlineData("company", "currentUser()", ProblemCode.Value)]
    [InlineData("assessedBy", "company", ProblemCode.Value)]
    public void A_value_that_might_not_fit_its_field_is_refused(string to, string text, ProblemCode code) =>
        Assert.Equal(code, Refused(() => Expression.Value(text, _fields, Field(to))).Code);

    [Fact]
    public void A_reference_takes_one_to_the_same_entity()
    {
        var company = Guid.NewGuid();

        Assert.Equal(company, Expression.Value("holder", _fields, Field("company")).ValueOf(new Dictionary<string, object?> { ["holder"] = company }, _me));
    }

    [Theory]
    [InlineData("(", ")", 32, true)]
    [InlineData("(", ")", 33, false)]
    [InlineData("not ", "", 32, true)]
    [InlineData("not ", "", 33, false)]
    [InlineData("(", "", 1000, false)]
    public void Parentheses_and_not_stand_in_each_other_only_so_deep(string opens, string closes, int times, bool allowed)
    {
        var text = $"{Times(opens, times)}days == 7{Times(closes, times)}";

        Assert.Equal(allowed, Record.Exception(() => Expression.Condition(text, _fields)) is null);
    }

    [Fact]
    public void An_expression_has_at_most_2000_characters_and_a_long_one_is_answered()
    {
        var longest = $"{Times("days == 1 or ", 153)}days == 7";

        Assert.Equal(1998, longest.Length);
        Assert.True(Expression.Condition(longest, _fields).IsTrue(_values, _me));
        Assert.Equal((2000, ProblemCode.Value), Refused(() => Expression.Condition($"{longest}   ", _fields)));
    }

    /// <summary>Whatever somebody writes, they are told where it is wrong, or it can be answered.</summary>
    [Fact]
    public void Any_text_is_answered_or_refused_at_one_of_its_characters()
    {
        string[] parts =
        [
            "status", "result", "note", "days", "assessedBy", "company", "nobody", "currentUser()", "currentUser", "'submitted'", "'x'", "''", "'", "7", "-7", "-", ".",
            "==", "!=", "=", "!", "and", "or", "not", "(", ")", " ", "\n", "\t", "é", "\u0000", "99999999999999999999",
        ];
        var random = new Random(2027);
        var answered = 0;
        foreach (var _ in Enumerable.Range(0, 20_000))
        {
            var text = string.Join(random.Next(4) == 0 ? "" : " ", random.GetItems(parts, random.Next(1, 9)));
            try
            {
                Expression.Condition(text, _fields).IsTrue(_values.Append(new("company", null)).ToDictionary(), _me);
                answered++;
            }
            catch (ExpressionException problem)
            {
                Assert.InRange(problem.At, 0, text.Length);
            }
        }

        Assert.NotEqual(0, answered);
    }

    private static string Times(string text, int times) => string.Concat(Enumerable.Repeat(text, times));

    private static (int At, ProblemCode Code) Refused(Action read)
    {
        var problem = Assert.Throws<ExpressionException>(read);
        return (problem.At, problem.Code);
    }

    private static Field Field(string name) => _fields.Single(field => field.Name == name);

    private static Field Of(string name, FieldType type) => new(name, new Dictionary<string, string>(), type, Required: false, Unique: false, MaxLength: null, Min: null, Max: null, Choices: []);

    private static Choice[] Choices(params string[] names) => [.. names.Select(name => new Choice(name, new Dictionary<string, string>()))];
}
