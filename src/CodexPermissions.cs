using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CodexCliProfileManager
{
    internal sealed class CodexPermissions
    {
        public static readonly CodexPermissions Inherit = new CodexPermissions(
            "inherit", "沿用 Codex 配置", "不额外覆盖沙箱与审批策略，完全沿用现有 Codex 全局配置（最稳妥）。");
        public static readonly CodexPermissions ReadOnly = new CodexPermissions(
            "read-only", "只读", "仅允许读取与分析，禁止改文件且不请求提权（最安全，适合代码审查与问答）。",
            "--sandbox", "read-only", "--ask-for-approval", "never");
        public static readonly CodexPermissions Ask = new CodexPermissions(
            "ask", "请求审批", "允许在工作区编辑；执行越权或高风险命令前由你确认（兼顾安全与效率）。",
            "--sandbox", "workspace-write", "--ask-for-approval", "on-request",
            "--config", "approvals_reviewer=user");
        public static readonly CodexPermissions AutoReview = new CodexPermissions(
            "auto-review", "自动审批", "允许在工作区编辑，权限请求由 Codex 自动审查（减少打断；需 CLI 支持 --approve-for-me）。",
            "--approve-for-me");
        public static readonly CodexPermissions FullAccess = new CodexPermissions(
            "full-access", "完全访问", "关闭文件沙箱且免审批直接执行命令（效率最高、风险最大，仅建议在可信仓库使用）。",
            "--sandbox", "danger-full-access", "--ask-for-approval", "never");

        public static readonly CodexPermissions[] Options = { Inherit, ReadOnly, Ask, AutoReview, FullAccess };

        private static readonly HashSet<string> ConflictingOptions = new HashSet<string>(StringComparer.Ordinal)
        {
            "--sandbox", "--ask-for-approval", "--approve-for-me", "--full-auto", "--add-dir",
            "--dangerously-bypass-approvals-and-sandbox", "--yolo", "--remote"
        };

        private static readonly Regex PermissionConfig = new Regex(
            @"^\s*['"" ]*(approval_policy|approvals_reviewer|sandbox_mode|sandbox_workspace_write|default_permissions|permissions|sandbox_permissions|windows)['"" ]*(\.|$)",
            RegexOptions.CultureInvariant);

        public readonly string Id;
        public readonly string DisplayName;
        public readonly string Description;
        private readonly string[] arguments;

        private CodexPermissions(string id, string displayName, string description, params string[] arguments)
        {
            Id = id;
            DisplayName = displayName;
            Description = description;
            this.arguments = arguments;
        }

        public static CodexPermissions Resolve(string id)
        {
            foreach (CodexPermissions option in Options)
                if (option.Id == id) return option;
            return Inherit;
        }

        public override string ToString()
        {
            return DisplayName;
        }

        public void Apply(List<string> target, IList<string> extraArguments)
        {
            if (this == Inherit) return;

            for (int index = 0; index < extraArguments.Count; index++)
            {
                string argument = extraArguments[index];
                if (argument == "--") break;

                int equals = argument.IndexOf('=');
                string option = equals < 0 ? argument : argument.Substring(0, equals);
                if (ConflictingOptions.Contains(option) || argument.StartsWith("-s", StringComparison.Ordinal) ||
                    argument.StartsWith("-a", StringComparison.Ordinal))
                    throw PermissionConflict(option);

                string config = null;
                if (argument == "-c" || argument == "--config")
                {
                    if (index + 1 < extraArguments.Count) config = extraArguments[++index];
                }
                else if (option == "--config")
                {
                    config = argument.Substring(equals + 1);
                }
                else if (argument.StartsWith("-c", StringComparison.Ordinal))
                {
                    config = argument.Substring(2).TrimStart('=');
                }

                if (config == null) continue;
                int assignment = config.IndexOf('=');
                if (assignment > 0 && PermissionConfig.IsMatch(config.Substring(0, assignment)))
                    throw PermissionConflict(config.Substring(0, assignment).Trim());
            }

            target.AddRange(arguments);
        }

        private static InvalidOperationException PermissionConflict(string option)
        {
            return new InvalidOperationException("额外启动参数中的 " + option +
                " 与主模型页的启动权限冲突。请移除该参数，或选择「沿用 Codex 配置」。");
        }
    }
}
