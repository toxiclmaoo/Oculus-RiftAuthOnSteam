using System.Collections.Generic;
using HarmonyLib;

namespace OculusAuth
{
	[HarmonyPatch(typeof(PhotonAuthenticator), "SetCustomAuthenticationParameters")]
	internal static class SetCustomAuthenticationParametersPatch
	{
		private static void Prefix(Dictionary<string, object> customAuthData)
		{
			if (customAuthData != null && OculusAuthFlow.IsOculusAuth)
			{
				customAuthData["Platform"] = "PC";
			}
		}
	}
}
