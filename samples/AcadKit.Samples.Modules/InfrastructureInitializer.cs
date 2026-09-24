using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using AcadKit.Bootstrapper;

namespace XX.CADPlugs.Infrastructure
{
    /// <summary>
    /// 基础设施层初始化器
    /// </summary>
    public static class InfrastructureInitializer
    {
        public static void Initialize()
        {
            try
            {
                InfrastructureConfiguration.EnableDiagnosticLogging = true;
                //配置自定义缓存 Key 前缀
                InfrastructureConfiguration.CustomCacheKeyPrefix = "XX_CADPlugs";

                //自动注册Dto和业务模块
                var assemblies = new[]
            {
                    // 1. Model 层：包含 [AutoRegisterDataModel] 标记的 DTO
                    Assembly.Load("XX.CADPlugs.Model"),
                    
                    // 2. Modules 层：包含 [AutoRegisterModule] 标记的业务模块
                    Assembly.Load("XX.CADPlugs.Modules")
                };

                // 启动框架，传入所有需要扫描的程序集
                InfrastructureBootstrapper.Init(assemblies);
            }
            catch (Exception ex)
            {
            }

        }
    }
}
