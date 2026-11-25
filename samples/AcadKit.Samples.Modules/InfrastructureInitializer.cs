using System;
using System.Diagnostics;
using System.Reflection;
using AcadKit.Bootstrapper;
using XX.CADPlugs.Model.Dtos;

namespace XX.CADPlugs
{
    /// <summary>
    /// 基础设施层初始化器
    /// </summary>
    public static class InfrastructureInitializer
    {
        public static void Initialize()
        {
            InfrastructureConfiguration.EnableDiagnosticLogging = false;
            //配置自定义缓存 Key 前缀
            InfrastructureConfiguration.CustomCacheKeyPrefix = "XX_CADPlugs";

            // 用类型引用取程序集，而不是按字符串 Assembly.Load：
            // 程序集名已在 csproj 中改为 AcadKit.Samples.*，旧字符串会在运行时抛 FileNotFoundException；
            // 类型引用由编译器校验，重命名程序集时会直接编译失败，不会静默漏注册。
            var assemblies = new Assembly[]
            {
                // 1. Model 层：包含 [AutoRegisterDataModel] 标记的 DTO
                typeof(DemoDto).Assembly,

                // 2. Modules 层：包含 [AutoRegisterModule] 标记的业务模块（即本程序集）
                typeof(InfrastructureInitializer).Assembly
            };

            try
            {
                // 启动框架，传入所有需要扫描的程序集
                InfrastructureBootstrapper.Init(assemblies);
            }
            catch (Exception ex)
            {
                // 不允许静默吞失败：先尽力写到命令行窗口，再抛出让 AutoCAD 报告初始化失败。
                var doc = Autodesk.AutoCAD.ApplicationServices.Application
                    .DocumentManager.MdiActiveDocument;
                string message = $"[AcadKit Samples] 初始化失败: {ex}";
                if (doc != null)
                    doc.Editor.WriteMessage("\n" + message);
                Debug.WriteLine(message);
                throw;
            }
        }
    }
}
