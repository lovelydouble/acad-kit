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
using AcadKit.Bootstrapper;
using XX.CADPlugs.Interceptor.Management;
using XX.CADPlugs.XXCADPlugsHandlers.Public;
using XX.CADPlugs.XXCADPlugsUI.RibbonMenu;

namespace XX.CADPlugs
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
