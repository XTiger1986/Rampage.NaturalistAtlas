using Microsoft.AspNetCore.Cors.Infrastructure;
using Rampage.Localization;
using Rampage.Management.Web;
using Rampage.Web.HealthChecks;
using Rampage.Web.Middleware;
using System.Globalization;

namespace Rampage.NaturalistAtlas.ManagementSite
{
    public class NaturalistAtlasManagementApplication : RampageManagementApplication
    {
        public const string CORS_POLICY_NAME = "AllowSpecificOrigin";

        public NaturalistAtlasManagementApplication() : base()
        {
            ApplicationBuilderCreated += (webBuilder, services) => {
                // 雪花机器码须在首次发号前绑定（工单处理等写路径会发号）；越界值直接抛出，宁可启动失败也不静默共用 0
                // The snowflake worker id must bind before the first id is issued (report handling does);
                // out-of-range values throw — fail at startup rather than silently sharing worker id 0
                Rampage.Utilities.SnowflakeTool.SetWorkerId(Internal.ManagementConfig.WorkerId);

                webBuilder.Services.AddRampageHealthChecks();
                webBuilder.Services.AddRouting(options => {
                    options.LowercaseUrls = true;
                    options.AppendTrailingSlash = true;
                });

                // 管理后台默认同域自调用 API；Cors:Enabled=false 时不注册策略，避免跨域中间件介入
                Rampage.Web.Cors.CorsOptions corsOptions = Rampage.Web.Cors.CorsOptions.Load();
                if (corsOptions.Enabled)
                {
                    webBuilder.Services.AddCors(options => {
                        Action<CorsPolicyBuilder> configure = policy => {
                            policy
                                .SetIsOriginAllowed(origin => Rampage.Web.Cors.CorsOptions.Load().IsOriginAllowed(origin))
                                .AllowAnyHeader()
                                .AllowAnyMethod()
                                .AllowCredentials();
                        };
                        options.AddPolicy(CORS_POLICY_NAME, configure);
                        options.AddDefaultPolicy(configure);
                    });
                }
            };
            ApplicationBuilt += (app, provider) => {
                // 链路ID最先挂，覆盖全部后续中间件与业务日志
                app.UseRampageCorrelationId();
            };

            ApplicationInitialized += (app, provider) => {
                // 管理界面固定中文：视图硬编码文案、侧栏菜单（manage_menu）与权限资源名都只有中文，按 Accept-Language
                // 切到 en-US 会让框架页面标题、分页、状态徽章与资源组名变成英文而其余仍是中文（中英混杂）。
                // 后台与 Rampage.Me 一律 zh-CN；面向访客的公开 WebApi 仍走 LocalizationLogic.GetCultureInfo。
                // The admin UI is Chinese-only (hard-coded view text, DB menus, resource names): switching to en-US
                // by Accept-Language yields a mixed-language UI, so pin zh-CN here like Rampage.Me does; the public
                // WebApi keeps resolving the culture from Accept-Language.
                LocalizationManager.CultureInfoGetter = static () => new CultureInfo("zh-CN");

                if (app is WebApplication webApp)
                {
                    webApp.MapRampageHealthChecks("/health");
                }
            };
        }

    }
}
