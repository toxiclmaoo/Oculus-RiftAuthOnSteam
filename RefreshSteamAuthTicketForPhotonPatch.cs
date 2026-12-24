using System;
using GorillaNetworking;
using HarmonyLib;

namespace OculusAuth
{
	[HarmonyPatch(typeof(PlayFabAuthenticator), "RefreshSteamAuthTicketForPhoton")]
	internal static class RefreshSteamAuthTicketForPhotonPatch
	{
		private static bool Prefix(Action<string> successCallback)
		{
			if (!OculusAuthFlow.IsOculusAuth)
			{
				return true;
			}
			OculusAuthFlow.RefreshPhotonNonce(successCallback);
			return false;
		}
	}
}
