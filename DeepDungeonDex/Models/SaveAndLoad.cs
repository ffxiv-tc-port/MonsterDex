namespace DeepDungeonDex.Models;

public interface ILoad : IDisposable
{
    public object Load(string str);
}

public interface ILoad<out T> : ILoad where T : class
{
    public new T Load(string str);
}
