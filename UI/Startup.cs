using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using TSY.XX.CADPlugs.Infrastructure.Bootstrapper;
using TSY.XX.CADPlugs.Main.Interceptor.Management;
using TSY.XX.CADPlugs.Main.XXCADPlugsHandlers.Public;
using TSY.XX.CADPlugs.Main.XXCADPlugsUI.RibbonMenu;

namespace TSY.XX.CADPlugs.Main
{
    /// <summary>
    /// 插件启动入口
    /// </summary>
    public class Startup : IExtensionApplication
    {
        /// <summary>
        /// 初始化
        /// </summary> 
        public void Initialize()
        {
           InfrastructureInitializer.Initialize();
        }

        /// <summary>
        /// 插件卸载或者AutoCAD正常关闭时清理资源
        /// </summary>
        public void Terminate()
        {
            InfrastructureBootstrapper.Terminate();
        }
    }
}
