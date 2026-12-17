using System;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;

namespace NPTP.InputSystemWrapper.CustomSetups
{
    public abstract class CustomLayout : CustomSetup
    {
        protected abstract InputDeviceMatcher Matches { get; }

        internal override void Register()
        {
            InputSystem.onFindLayoutForDevice -= FindLayoutForDevice;
            InputSystem.onFindLayoutForDevice += FindLayoutForDevice;
            InputSystem.RegisterLayout(SetupType, Name, Matches);
        }

        private string FindLayoutForDevice(ref InputDeviceDescription description, string matchedLayout,
            InputDeviceExecuteCommandDelegate executeDeviceCommand)
        {
            return matchedLayout != Name && Matches.MatchPercentage(description) > 0 ? Name : null;
        }
    }

    public abstract class CustomLayout<T> : CustomLayout where T : InputControl
    {
        protected sealed override Type SetupType => typeof(T);
    }
}
