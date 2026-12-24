using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using GorillaNetworking;
using HarmonyLib;
using PlayFab;
using UnityEngine;
using UnityEngine.Networking;

namespace OculusAuth
{
	internal static class OculusAuthConfig
	{
		public const string GameDirectory = @"C:\Program Files (x86)\Steam\steamapps\common\Gorilla Tag";
		public static readonly string TokenPath = Path.Combine(GameDirectory, "access_token.txt");
	}

	[HarmonyPatch(typeof(PlayFabAuthenticator), "BeginLoginFlow")]
	internal static class BeginLoginFlowPatch
	{
		private static bool Prefix(PlayFabAuthenticator __instance)
		{
			OculusAuthFlow.Start(__instance);
			return false;
		}
	}

	[HarmonyPatch(typeof(PlayFabAuthenticator), "AuthenticateWithPlayFab")]
	internal static class AuthenticateWithPlayFabPatch
	{
		private static bool Prefix(PlayFabAuthenticator __instance)
		{
			OculusAuthFlow.Start(__instance);
			return false;
		}
	}

	[HarmonyPatch(typeof(PlayFabAuthenticator), "AdvanceLogin")]
	internal static class AdvanceLoginPatch
	{
		private static bool Prefix(PlayFabAuthenticator __instance)
		{
			Traverse.Create(__instance).Method("AuthenticateWithPhoton").GetValue();
			return false;
		}
	}

	internal static class OculusAuthFlow
	{
		private class MothershipLoginResult
		{
			public string Token;
			public string MothershipPlayerId;
		}

		[Serializable]
		private class PlayfabAuthRequestData
		{
			public string AppId;
			public string Nonce;
			public string OculusId;
			public string Platform;
			public string AgeCategory;
			public string MothershipEnvId;
			public string MothershipDeploymentId;
			public string MothershipToken;
			public string MothershipId;
		}

		private static bool running;
		private static float lastTokenWarning;
		internal static bool IsOculusAuth;
		internal static string CurrentToken;

		public static void ApplyOptionalPatches(Harmony harmony)
		{
			Type metaAuthenticator = AccessTools.TypeByName("MetaAuthenticator");
			if (metaAuthenticator != null)
			{
				MethodInfo start = AccessTools.Method(metaAuthenticator, "Start");
				if (start != null)
				{
					harmony.Patch(start, new HarmonyMethod(typeof(OculusAuthFlow).GetMethod("SkipMetaStart", BindingFlags.Static | BindingFlags.NonPublic)));
				}
			}
		}

		private static bool SkipMetaStart()
		{
			return false;
		}

		internal static void RefreshPhotonNonce(Action<string> successCallback)
		{
			string token = CurrentToken ?? ReadToken();
			if (string.IsNullOrEmpty(token))
			{
				Debug.LogError("[OculusAuth] Cannot refresh Photon nonce: no access token.");
				successCallback?.Invoke(null);
				return;
			}
			OculusAPI.GetNonce(token, nonce =>
			{
				if (string.IsNullOrEmpty(nonce))
				{
					Debug.LogError("[OculusAuth] Failed to refresh Photon nonce.");
				}
				successCallback?.Invoke(nonce);
			});
		}

		private static void PhotonAuthWithNonce(Traverse t, string nonce)
		{
			Debug.Log("[OculusAuth] Completing Photon authentication...");
			if (string.IsNullOrEmpty(nonce))
			{
				Debug.LogError("[OculusAuth] Nonce empty");
				t.Method("SetLoginFailed").GetValue();
			}
			else
			{
				t.Field("_nonce").SetValue(nonce);
				t.Method("AdvanceLogin", Array.Empty<object>()).GetValue();
				Debug.Log("[OculusAuth] Authentication complete!");
			}
		}

		public static void Start(PlayFabAuthenticator auth)
		{
			if (auth == null || running)
			{
				return;
			}
			running = true;
			IsOculusAuth = true;
			auth.StartCoroutine(Run(auth));
		}

		private static IEnumerator Run(PlayFabAuthenticator auth)
		{
			EnsureTokenFile();
			string token = ReadToken();
			while (string.IsNullOrEmpty(token))
			{
				if (Time.unscaledTime - lastTokenWarning > 10f)
				{
					lastTokenWarning = Time.unscaledTime;
					Debug.LogWarning("[OculusAuth] Waiting for access token in " + OculusAuthConfig.TokenPath);
				}
				yield return new WaitForSecondsRealtime(2f);
				token = ReadToken();
			}

			Debug.Log("[OculusAuth] Access token found, authenticating application.");
			string appToken = null;
			bool appAuthDone = false;
			OculusAPI.AuthenticateApplication(token, result =>
			{
				appToken = result;
				appAuthDone = true;
			});
			float appDeadline = Time.unscaledTime + 20f;
			yield return new WaitUntil(() => appAuthDone || Time.unscaledTime > appDeadline);
			if (string.IsNullOrEmpty(appToken))
			{
				Debug.LogError("[OculusAuth] Failed to authenticate application.");
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
				running = false;
				yield break;
			}
			token = appToken;
			CurrentToken = token;
			Debug.Log("[OculusAuth] Application authenticated, requesting id and nonces.");
			OculusAPI.GetIdsResponse ids = null;
			string pfNonce = null;
			bool meDone = false;
			bool pfNonceDone = false;
			OculusAPI.GetMe(token, result =>
			{
				ids = result;
				meDone = true;
			});
			OculusAPI.GetNonce(token, result =>
			{
				pfNonce = result;
				pfNonceDone = true;
			});

			float deadline = Time.unscaledTime + 35f;
			yield return new WaitUntil(() => (meDone && pfNonceDone) || Time.unscaledTime > deadline);

			string id = ids?.id;
			if (string.IsNullOrEmpty(id))
			{
				id = ids?.org_scoped_id;
			}
			if (meDone && pfNonceDone && !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(pfNonce))
			{
				Debug.Log("[OculusAuth] Got oculus id and nonce, logging in with Mothership. id=" + id + " org_scoped_id=" + (ids?.org_scoped_id ?? ""));
				yield return Authenticate(auth, id, pfNonce, token);
			}
			else
			{
				Debug.LogError("[OculusAuth] Failed to fetch oculus id or nonce. me=" + meDone + " pfNonce=" + pfNonceDone + " id=" + !string.IsNullOrEmpty(id));
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
			}
			running = false;
		}

		private static IEnumerator Authenticate(PlayFabAuthenticator auth, string id, string pfNonce, string token)
		{
			auth.userID = "OCULUS" + id;
			if (!MothershipClientApiUnity.IsEnabled())
			{
				Debug.LogError("[OculusAuth] Mothership is not enabled.");
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
				yield break;
			}

			MothershipClientApiUnity.ForgetAllCredentials();
			MothershipLoginResult mothershipResult = null;
			for (int attempt = 0; attempt < 2; attempt++)
			{
				string mothershipNonce = null;
				bool nonceDone = false;
				OculusAPI.GetNonce(token, result =>
				{
					mothershipNonce = result;
					nonceDone = true;
				});
				float nonceDeadline = Time.unscaledTime + 15f;
				yield return new WaitUntil(() => nonceDone || Time.unscaledTime > nonceDeadline);
				if (string.IsNullOrEmpty(mothershipNonce))
				{
					Debug.LogError("[OculusAuth] Failed to get Mothership nonce.");
					break;
				}

				MothershipError mothershipError = null;
				int mothershipStatus = 0;
				bool mothershipDone = false;
				MothershipClientApiUnity.LogInWithRift(mothershipNonce, id, response =>
				{
					try
					{
						mothershipResult = new MothershipLoginResult
						{
							Token = response.Token,
							MothershipPlayerId = response.MothershipPlayerId
						};
					}
					catch (Exception ex)
					{
						Debug.LogError("[OculusAuth] Failed to read Mothership login response: " + ex.Message);
					}
					mothershipDone = true;
				}, delegate(MothershipError err, int det)
				{
					mothershipError = err;
					mothershipStatus = det;
					mothershipDone = true;
				});

				float mothershipDeadline = Time.unscaledTime + 35f;
				yield return new WaitUntil(() => mothershipDone || Time.unscaledTime > mothershipDeadline);
				if (mothershipResult != null && !string.IsNullOrEmpty(mothershipResult.Token) && !string.IsNullOrEmpty(mothershipResult.MothershipPlayerId))
				{
					break;
				}
				Debug.LogError("[OculusAuth] Mothership LogInWithRift attempt " + (attempt + 1) + " failed: " + (mothershipError?.Message ?? "no response") + " code=" + (mothershipError?.MothershipErrorCode ?? "") + " trace=" + (mothershipError?.TraceId ?? "") + " status=" + mothershipStatus + " done=" + mothershipDone);
				if (mothershipStatus != 0)
				{
					break;
				}
			}
			if (mothershipResult == null || string.IsNullOrEmpty(mothershipResult.Token) || string.IsNullOrEmpty(mothershipResult.MothershipPlayerId))
			{
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
				yield break;
			}

			MothershipClientApiUnity.OpenNotificationsSocket();
			PlayfabAuthRequestData data = new PlayfabAuthRequestData
			{
				AppId = PlayFabSettings.TitleId,
				Platform = "PC",
				OculusId = id,
				Nonce = pfNonce,
				MothershipToken = mothershipResult.Token,
				MothershipId = mothershipResult.MothershipPlayerId,
				AgeCategory = KIDAgeGate.UserAge.ToString(),
				MothershipDeploymentId = MothershipClientApiUnity.DeploymentId,
				MothershipEnvId = MothershipClientApiUnity.EnvironmentId
			};

			PlayFabAuthenticator.PlayfabAuthResponseData response = null;
			yield return auth.StartCoroutine(PostPlayFabAuthentication(data, result => response = result));
			if (response == null || string.IsNullOrEmpty(response.SessionTicket))
			{
				Debug.LogError("[OculusAuth] PlayFab authentication failed.");
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
				yield break;
			}

			PlayFabSettings.staticPlayer = new PlayFabAuthenticationContext(response.SessionTicket, response.EntityToken, response.PlayFabId, response.EntityId, response.EntityType);
			Traverse.Create(auth).Field("_playFabPlayerIdCache").SetValue(response.PlayFabId);
			Traverse.Create(auth).Field("_sessionTicket").SetValue(response.SessionTicket);
			if (DateTime.TryParse(response.AccountCreationIsoTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime accountCreation))
			{
				Traverse.Create(auth).Field("_playFabAccountCreationDateCache").SetValue(accountCreation);
			}
			string photonNonce = null;
			bool photonNonceDone = false;
			OculusAPI.GetNonce(token, result =>
			{
				photonNonce = result;
				photonNonceDone = true;
			});
			float photonNonceDeadline = Time.unscaledTime + 15f;
			yield return new WaitUntil(() => photonNonceDone || Time.unscaledTime > photonNonceDeadline);
			if (string.IsNullOrEmpty(photonNonce))
			{
				Debug.LogError("[OculusAuth] Failed to get Photon nonce.");
				Traverse.Create(auth).Method("SetLoginFailed").GetValue();
				yield break;
			}
			Debug.Log("[OculusAuth] PlayFab authenticated, finishing Photon login.");
			PhotonAuthWithNonce(Traverse.Create(auth), photonNonce);
		}

		private static IEnumerator PostPlayFabAuthentication(PlayfabAuthRequestData data, Action<PlayFabAuthenticator.PlayfabAuthResponseData> callback)
		{
			string url = BackendApiUrl.Build(PlayFabAuthenticatorSettings.AuthApiBaseUrl, "/api/PlayFabAuthentication");
			using (UnityWebRequest request = new UnityWebRequest(url, "POST"))
			{
				byte[] bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(data));
				request.uploadHandler = new UploadHandlerRaw(bytes);
				request.downloadHandler = new DownloadHandlerBuffer();
				request.SetRequestHeader("Content-Type", "application/json");
				request.timeout = 30;
				yield return request.SendWebRequest();
				if (request.result == UnityWebRequest.Result.ConnectionError || request.result == UnityWebRequest.Result.ProtocolError)
				{
					Debug.LogError("[OculusAuth] HTTP ERROR: " + request.error + "\nMessage: " + (request.downloadHandler?.text ?? string.Empty));
					callback?.Invoke(null);
					yield break;
				}
				callback?.Invoke(JsonUtility.FromJson<PlayFabAuthenticator.PlayfabAuthResponseData>(request.downloadHandler.text));
			}
		}

		private static void EnsureTokenFile()
		{
			try
			{
				if (!File.Exists(OculusAuthConfig.TokenPath))
				{
					File.WriteAllText(OculusAuthConfig.TokenPath, string.Empty);
					Debug.Log("[OculusAuth] Created " + OculusAuthConfig.TokenPath);
				}
			}
			catch (Exception ex)
			{
				Debug.LogError("[OculusAuth] Could not create " + OculusAuthConfig.TokenPath + ": " + ex.Message);
			}
		}

		private static string ReadToken()
		{
			try
			{
				return File.Exists(OculusAuthConfig.TokenPath) ? File.ReadAllText(OculusAuthConfig.TokenPath).Trim() : string.Empty;
			}
			catch (Exception ex)
			{
				Debug.LogError("[OculusAuth] Could not read " + OculusAuthConfig.TokenPath + ": " + ex.Message);
				return string.Empty;
			}
		}
	}
}
