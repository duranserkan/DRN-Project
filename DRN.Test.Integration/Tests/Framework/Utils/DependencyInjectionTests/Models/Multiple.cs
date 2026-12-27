namespace DRN.Test.Integration.Tests.Framework.Utils.DependencyInjectionTests.Models;

public interface IMultiple
{
}

[Transient<IMultiple>(RegistrationMode.Add)]
public class Multiple : IMultiple
{
    public IMultipleIndependent Independent { get; }

    public Multiple(IMultipleIndependent independent)
    {
        Independent = independent;
    }
}

[Transient<IMultiple>(RegistrationMode.Add)]
public class Multiple2 : IMultiple
{
}
