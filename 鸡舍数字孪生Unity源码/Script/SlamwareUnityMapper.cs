using System;
using UnityEngine;

[Serializable]
public class SlamwareMapInfo
{
    public int width = 1129;
    public int height = 1615;
    public float resolution = 0.05f;
    public float originX = -41.550018f;
    public float originY = -47.349991f;
    public string rowOrder = "top_to_bottom";
}

[Serializable]
public class SlamwareUnityCalibration
{
    public float scale = 1.0f;
    public float rotationRad = 0.0f;
    public float offsetX = 0.0f;
    public float offsetZ = 0.0f;
    public float groundY = 0.0f;
    public float robotYawOffsetDeg = 0.0f;
    public bool invertYaw = true;
}

public class SlamwareUnityMapper : MonoBehaviour
{
    [Header("Map Info")]
    public SlamwareMapInfo mapInfo = new SlamwareMapInfo();

    [Header("Unity Calibration")]
    public SlamwareUnityCalibration calibration = new SlamwareUnityCalibration();

    public Vector2 GridToMap(int row, int col)
    {
        float mapX = mapInfo.originX + (col + 0.5f) * mapInfo.resolution;

        float mapY;

        if (mapInfo.rowOrder == "top_to_bottom")
        {
            mapY = mapInfo.originY + (mapInfo.height - row - 0.5f) * mapInfo.resolution;
        }
        else
        {
            mapY = mapInfo.originY + (row + 0.5f) * mapInfo.resolution;
        }

        return new Vector2(mapX, mapY);
    }

    public Vector3 MapToUnity(float mapX, float mapY)
    {
        float cos = Mathf.Cos(calibration.rotationRad);
        float sin = Mathf.Sin(calibration.rotationRad);

        float unityX = calibration.scale * (mapX * cos - mapY * sin) + calibration.offsetX;
        float unityZ = calibration.scale * (mapX * sin + mapY * cos) + calibration.offsetZ;
        float unityY = calibration.groundY;

        return new Vector3(unityX, unityY, unityZ);
    }

    public Vector3 GridToUnity(int row, int col)
    {
        Vector2 map = GridToMap(row, col);
        return MapToUnity(map.x, map.y);
    }

    public Quaternion MapYawToUnityRotation(float robotThetaRad)
    {
        float yawRad = robotThetaRad + calibration.rotationRad;
        float yawDeg = yawRad * Mathf.Rad2Deg;

        if (calibration.invertYaw)
        {
            yawDeg = -yawDeg;
        }

        yawDeg += calibration.robotYawOffsetDeg;

        return Quaternion.Euler(0f, yawDeg, 0f);
    }
}