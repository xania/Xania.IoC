using System.Threading.Tasks;
namespace Xania.IoC
{
    // A more derived marker can be used wherever a shorter lifetime is allowed.
    // Keys themselves are invariant, so their declared lifetime cannot change.
    public abstract class Transient
    {
        private protected Transient() { }
    }

    public abstract class Scoped : Transient
    {
        private protected Scoped() { }
    }

    public sealed class Singleton : Scoped
    {
        private Singleton() { }
    }

    public interface IResolver<TLifetime> where TLifetime : Transient
    {
        ValueTask<T> Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
            where TDependencyLifetime : TLifetime;
    }
}
