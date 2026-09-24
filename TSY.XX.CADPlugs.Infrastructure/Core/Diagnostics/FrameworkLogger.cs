using System;
using System.Diagnostics;
using TSY.XX.CADPlugs.Infrastructure.Bootstrapper;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 框架统一日志辅助类，所有日志输出必须通过此类，由配置统一控制。
    /// </summary>
    internal static class FrameworkLogger
    {
        /// <summary>
        /// 关键日志是否启用（读取 <see cref="InfrastructureConfiguration.EnableDiagnosticLogging"/>）。
        /// 供调用方在构造日志字符串前判断，避免日志关闭时仍进行无谓的字符串插值分配。
        /// </summary>
        public static bool LogEnabled => InfrastructureConfiguration.EnableDiagnosticLogging;

        /// <summary>
        /// 详细日志是否启用（需 EnableDiagnosticLogging 且 EnableVerboseLogging）。
        /// 供调用方在构造日志字符串前判断，避免日志关闭时仍进行无谓的字符串插值分配。
        /// </summary>
        public static bool VerboseEnabled =>
            InfrastructureConfiguration.EnableDiagnosticLogging &&
            InfrastructureConfiguration.EnableVerboseLogging;

        /// <summary>
        /// 输出关键日志（受 <see cref="InfrastructureConfiguration.EnableDiagnosticLogging"/> 控制）
        /// </summary>
        public static void Log(string message)
        {
            if (LogEnabled)
                Debug.WriteLine(message);
        }

        /// <summary>
        /// 输出详细日志（受 <see cref="InfrastructureConfiguration.EnableVerboseLogging"/> 控制，
        /// 且必须 EnableDiagnosticLogging 为 true）
        /// </summary>
        public static void Verbose(string message)
        {
            if (VerboseEnabled)
                Debug.WriteLine(message);
        }

        /// <summary>
        /// 带格式化的关键日志输出
        /// </summary>
        public static void Log(string format, params object[] args)
        {
            if (LogEnabled)
                Debug.WriteLine(string.Format(format, args));
        }

        /// <summary>
        /// 带格式化的详细日志输出
        /// </summary>
        public static void Verbose(string format, params object[] args)
        {
            if (VerboseEnabled)
                Debug.WriteLine(string.Format(format, args));
        }
    }
}