using Slipway.Model;

namespace Slipway.Server;

public sealed class RefusedApplicationException(IReadOnlyList<Problem> problems)
    : Exception(string.Join(Environment.NewLine, problems.Prepend<object>("The application cannot run.")))
{
    public IReadOnlyList<Problem> Problems => problems;
}
