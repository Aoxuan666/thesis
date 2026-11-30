using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;

[RequireComponent(typeof(RawImage))]
public class PhotoPreviewLoader : MonoBehaviour
{
    [TextArea]
    public string imageUrl;

    private RawImage photoRawImage;

    private void Awake()
    {
        photoRawImage = GetComponent<RawImage>();
    }

    private void Start()
    {
        StartCoroutine(LoadPhoto());
    }

    private IEnumerator LoadPhoto()
    {
        using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(imageUrl))
        {
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("Õº∆¨º”‘ÿ ß∞‹£∫" + request.error);
                yield break;
            }

            photoRawImage.texture = DownloadHandlerTexture.GetContent(request);
            photoRawImage.color = Color.white;
        }
    }
}