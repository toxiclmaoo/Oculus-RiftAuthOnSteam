using System;
using System.Collections;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

public static class OculusAPI
{
	public class HttpResponse
	{
		public long status_code;
		public string data;
	}

	public class NonceResponse
	{
		public string nonce { get; set; }
	}

	public class GetIdsResponse
	{
		public string id { get; set; }
		public string org_scoped_id { get; set; }
	}

	public class AuthenticateApplicationResponse
	{
		public string access_token { get; set; }
	}

	internal static MonoBehaviour CoroutineRunner;

	public static void AuthenticateApplication(string token, Action<string> callback)
	{
		string url = "https://graph.oculus.com/authenticate_application?access_token=" + Uri.EscapeDataString(token) + "&app_id=3262063300561328";
		SendPost(url, "{}", response =>
		{
			if (response.status_code != 200L)
			{
				Debug.LogError("Failed to authenticate application: Error " + response.data);
				callback?.Invoke(null);
				return;
			}
			AuthenticateApplicationResponse result = JsonConvert.DeserializeObject<AuthenticateApplicationResponse>(response.data);
			callback?.Invoke(result?.access_token);
		});
	}

	public static void GetNonce(string token, Action<string> callback)
	{
		SendPost("https://graph.oculus.com/user_nonce_generate?access_token=" + Uri.EscapeDataString(token), "{}", response =>
		{
			if (response.status_code != 200L)
			{
				Debug.LogError("Failed to get nonce: Error " + response.data);
				callback?.Invoke(null);
				return;
			}
			NonceResponse nonce = JsonConvert.DeserializeObject<NonceResponse>(response.data);
			callback?.Invoke(nonce?.nonce);
		});
	}

	public static void GetMe(string token, Action<GetIdsResponse> callback)
	{
		SendGet("https://graph.oculus.com/me?access_token=" + Uri.EscapeDataString(token) + "&fields=id,org_scoped_id", response =>
		{
			if (response.status_code != 200L)
			{
				SendGet("https://graph.oculus.com/me?access_token=" + Uri.EscapeDataString(token), fallback =>
				{
					if (fallback.status_code != 200L)
					{
						Debug.LogError("Failed to get me: Error " + fallback.data);
						callback?.Invoke(null);
						return;
					}
					callback?.Invoke(JsonConvert.DeserializeObject<GetIdsResponse>(fallback.data));
				});
				return;
			}
			callback?.Invoke(JsonConvert.DeserializeObject<GetIdsResponse>(response.data));
		});
	}

	private static void SendPost(string url, string body, Action<HttpResponse> callback)
	{
		if (CoroutineRunner == null)
		{
			Debug.LogError("OculusAPI has no coroutine runner.");
			callback?.Invoke(new HttpResponse { status_code = 0L, data = "No coroutine runner" });
			return;
		}
		CoroutineRunner.StartCoroutine(RequestRoutine(url, "POST", body, callback));
	}

	private static void SendGet(string url, Action<HttpResponse> callback)
	{
		if (CoroutineRunner == null)
		{
			Debug.LogError("OculusAPI has no coroutine runner.");
			callback?.Invoke(new HttpResponse { status_code = 0L, data = "No coroutine runner" });
			return;
		}
		CoroutineRunner.StartCoroutine(RequestRoutine(url, "GET", null, callback));
	}

	private static IEnumerator RequestRoutine(string url, string method, string body, Action<HttpResponse> callback)
	{
		using (UnityWebRequest request = new UnityWebRequest(url, method))
		{
			if (body != null)
			{
				request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(body));
			}
			request.downloadHandler = new DownloadHandlerBuffer();
			request.SetRequestHeader("Content-Type", "application/json");
			request.timeout = 30;
			yield return request.SendWebRequest();

			HttpResponse response = new HttpResponse
			{
				status_code = request.responseCode,
				data = request.downloadHandler?.text ?? string.Empty
			};
			callback?.Invoke(response);
		}
	}
}
