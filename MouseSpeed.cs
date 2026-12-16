using System;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    double mouseSpeedFactor = 1.0;
    double pointerTravelX, pointerTravelY;
    double viewPointerRemainderX, viewPointerRemainderY;

    static double MouseSpeedFactor(int speed)
    {
        // 按 Windows 指针速度的固定倍率换算，默认 10 档为原比例。
        if (speed < 1 || speed > 20) return 1.0;
        if (speed >= 10) return 1.0 + (speed - 10) / 4.0;
        if (speed >= 3) return (speed - 2) / 8.0;
        return speed / 32.0;
    }

    void RefreshMouseSpeed()
    {
        ApplyMouseSpeed(CurrentMouseSpeed());
    }

    void ApplyMouseSpeed(int systemSpeed)
    {
        // 视角和指针共用系统倍率，分别保留位移余量。
        double factor = MouseSpeedFactor(systemSpeed);
        if (mouseSpeedFactor == factor) return;
        mouseSpeedFactor = factor;
        ResetPointerMovement();
        viewPointerRemainderX = viewPointerRemainderY = 0;
    }

    void ResetPointerMovement()
    {
        pointerTravelX = pointerTravelY = 0;
    }

    // 倍率只由系统档位决定。对累计行程取整再作差，让慢划、快划和反向都与分包无关。
    int ScalePointerMovement(int movement, ref double travel)
    {
        if (movement == 0) return 0;
        double before = Math.Round(travel);
        travel += movement * mouseSpeedFactor;
        return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, Math.Round(travel) - before));
    }

    static int CurrentMouseSpeed()
    {
        int value = SystemInformation.MouseSpeed;
        return value >= 1 && value <= 20 ? value : 10;
    }
}
