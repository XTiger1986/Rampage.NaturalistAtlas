using Microsoft.AspNetCore.Mvc;
using Rampage.DependencyInjection;
using Rampage.Management.Mvc;
using Rampage.Management.Permission;
using Rampage.Model;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.Validation;
using System;

namespace Rampage.NaturalistAtlas.ManagementSite.InternalApi
{
    /// <summary>
    /// 常规设置接口：合并表单已声明项并批量校验城市。
    /// </summary>
    [Route("api/setting")]
    public class SettingApiController : NaturalistAtlasManagementApiController
    {
        [Auto]
        protected ISettingService SettingService = default!;

        [Auto]
        protected ICityService CityService = default!;


        /// <summary>
        /// 保存常规设置：先校验默认城市与采集城市清单均指向真实存在的城市，
        /// 再落库（裸 Id 手填曾造成看板空转与采集空跑，入口处直接拦截）
        /// Save the general settings: default and collection cities must reference real
        /// cities before persisting (bare hand-typed ids once left an empty dashboard and an
        /// idle collector; block them at the entry)
        /// </summary>
        /// <param name="setting">常规设置 / The settings</param>
        /// <returns>保存结果 / The save result</returns>
        [PermissionAction(Title = "保存常规设置", Resource = "SettingOperation")]
        [RecordOperationFilter]
        [HttpPost("general/save")]
        public R QuerySaveGeneralSetting([FromForm][ValidAttribute] GeneralSetting setting)
        {
            try
            {
                GeneralSetting current = SettingService.GetSetting<GeneralSetting>();
                string? error = GeneralSettingEdit.Apply(current, setting, Request.Form.Keys, CityService.GetAdminCityOptions());
                return error == null ? SettingService.SaveSetting(current, CurrentAdmin!.Id) : R.Failure(error);
            }
            catch (Exception ex)
            {
                LogError(ex);
                return R.Failure(ex.Message);
            }
        }

    }
}
