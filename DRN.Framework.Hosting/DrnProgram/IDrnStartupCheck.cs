namespace DRN.Framework.Hosting.DrnProgram;

/// <summary>Provider-neutral startup validation check executed by <see cref="DrnProgramBase{TProgram}"/> before serving traffic.</summary>
public interface IDrnStartupCheck
{
    Task ValidateAsync(CancellationToken cancellationToken = default);
}
