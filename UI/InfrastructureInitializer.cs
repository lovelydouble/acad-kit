using EasyElasticLogger.NETFramework.ES.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using TSY.XX.CADPlugs.Infrastructure.Bootstrapper;

namespace TSY.XX.CADPlugs.Main.Infrastructure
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
                InfrastructureConfiguration.CustomCacheKeyPrefix = "TSY_XX_CADPlugs";

                //自动注册Dto和业务模块
                var assemblies = new[]
            {
                    // 1. Model 层：包含 [AutoRegisterDataModel] 标记的 DTO
                    Assembly.Load("Crfsdi.Cabling.Model"),
                    Assembly.Load("Crfsdi.SAG.Model"),
                    
                    // 2. Modules 层：包含 [AutoRegisterModule] 标记的业务模块
                    Assembly.Load("Crfsdi.Cabling.UI"),
                    Assembly.Load("Crfsdi.SAG.UI")
                };

                // 启动框架，传入所有需要扫描的程序集
                InfrastructureBootstrapper.Init(assemblies);
            }
            catch (Exception ex)
            {
                ElasticLogger.Error("基础设施层初始化失败", ex);
            }

        }
    }
}
