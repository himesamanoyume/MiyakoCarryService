#if DEBUG
// netstandard2.1 的 BCL 里没有 ModuleInitializerAttribute（.NET 5+ 才有），这里补一个内部定义。
// 编译期只需按全名 System.Runtime.CompilerServices.ModuleInitializerAttribute 找到它即可。
// 已确认本项目的所有引用程序集都没有定义该类型，不存在二义性。

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute
    {
    }
}
#endif
