using System.Collections;
using System;
using UnityEngine;
using UnityEngine.EventSystems;

public class RobotMotionHoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    [SerializeField] private float repeatInterval = 0.7f;

    private RobotMotionApiClient client;
    private int direction;
    private Coroutine repeatCoroutine;
    private Func<bool> canSend;

    public void Configure(RobotMotionApiClient motionClient, int moveDirection, Func<bool> sendPermission = null)
    {
        client = motionClient;
        direction = moveDirection;
        canSend = sendPermission;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (canSend != null && !canSend()) return;
        StopRepeating();
        SendMoveCommand();
        repeatCoroutine = StartCoroutine(RepeatWhileHeld());
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        StopRepeating();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        StopRepeating();
    }

    private IEnumerator RepeatWhileHeld()
    {
        WaitForSeconds wait = new WaitForSeconds(repeatInterval);
        while (true)
        {
            yield return wait;
            if (canSend != null && !canSend())
            {
                repeatCoroutine = null;
                yield break;
            }
            SendMoveCommand();
        }
    }

    private void SendMoveCommand()
    {
        if (client == null) return;

        switch (direction)
        {
            case 0:
                client.MoveForward();
                break;
            case 1:
                client.MoveBackward();
                break;
            case 2:
                client.TurnRight();
                break;
            case 3:
                client.TurnLeft();
                break;
        }
    }

    private void StopRepeating()
    {
        if (repeatCoroutine == null) return;
        StopCoroutine(repeatCoroutine);
        repeatCoroutine = null;
    }

    private void OnDisable()
    {
        StopRepeating();
    }
}
