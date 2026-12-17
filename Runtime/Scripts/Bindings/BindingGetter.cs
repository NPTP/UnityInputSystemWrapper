using System;
using System.Collections.Generic;
using NPTP.InputSystemWrapper.Enums;
using NPTP.InputSystemWrapper.Data;
using NPTP.InputSystemWrapper.Utilities;
using UnityEngine.AddressableAssets;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace NPTP.InputSystemWrapper.Bindings
{
    internal static class BindingGetter
    {
        private static readonly CompositePart[] compositeParts =
            (CompositePart[])Enum.GetValues(typeof(CompositePart));

        /// <summary>
        /// What to display for a run of bindings. Each binding names its own device, so a scheme spanning
        /// a keyboard and a mouse reads each control from the data for the device it belongs to.
        /// <para>
        /// A device's binding data is loaded here and recorded in held, so whatever owns the result knows
        /// what to give back.
        /// </para>
        /// </summary>
        internal static IReadOnlyList<BindingInfo> GetBindingInfos(InputData inputData, IReadOnlyList<string> schemeDeviceLayouts, ReadOnlyArray<InputBinding> bindings,
            InputBinding bindingMask, int startIndex, int count, List<AssetReference> held,
            Dictionary<string, BindingData> loadedByDevice, List<CompositePart> parts)
        {
            List<BindingInfo> bindingInfos = new();

            for (int i = startIndex; i < startIndex + count; i++)
            {
                InputBinding binding = bindings[i];
                if (!bindingMask.Matches(binding) || !ControlPath.TryParse(binding.effectivePath, out ControlPath controlPath))
                {
                    continue;
                }

                string displayLayoutName = GetDisplayLayoutName(inputData, schemeDeviceLayouts, controlPath.DeviceLayoutName);
                BindingData bindingData = AcquireBindingDataOnce(inputData, displayLayoutName, held, loadedByDevice);
                BindingInfo bindingInfo = bindingData == null ? null : AcquireBindingInfo(bindingData, controlPath.PathOnDevice, held);
                if (bindingInfo == null && displayLayoutName != controlPath.DeviceLayoutName)
                {
                    bindingData = AcquireBindingDataOnce(inputData, controlPath.DeviceLayoutName, held, loadedByDevice);
                    bindingInfo = bindingData == null ? null : AcquireBindingInfo(bindingData, controlPath.PathOnDevice, held);
                }

                if (bindingInfo != null)
                {
                    bindingInfos.Add(bindingInfo);
                    parts?.Add(GetCompositePart(binding));
                }
            }

            return bindingInfos;
        }

        /// <summary>
        /// A device's binding data, taken once however many of these bindings are on that device. Every
        /// part of a composite shares one device, so acquiring per binding would take the same asset over
        /// and over for nothing.
        /// </summary>
        private static BindingData AcquireBindingDataOnce(InputData inputData, string deviceLayoutName,
            List<AssetReference> held, Dictionary<string, BindingData> loadedByDevice)
        {
            if (loadedByDevice.TryGetValue(deviceLayoutName, out BindingData alreadyLoaded))
            {
                return alreadyLoaded;
            }

            BindingData bindingData = AcquireBindingData(inputData, deviceLayoutName, held);
            loadedByDevice[deviceLayoutName] = bindingData;
            return bindingData;
        }

        /// <summary>
        /// Which part of its composite a binding is, or DontIsolatePart when it is not part of one.
        /// </summary>
        internal static CompositePart GetCompositePart(InputBinding binding)
        {
            if (!binding.isPartOfComposite)
            {
                return CompositePart.DontIsolatePart;
            }

            foreach (CompositePart compositePart in compositeParts)
            {
                if (compositePart.Matches(binding))
                {
                    return compositePart;
                }
            }

            return CompositePart.DontIsolatePart;
        }

        /// <summary>
        /// What a run of bindings will need, worked out without loading anything: the device and the
        /// path on it for each binding that has one. Feeding both the loading paths from this keeps them
        /// describing the same set of entries.
        /// </summary>
        internal static List<(string DeviceLayoutName, string PathOnDevice, CompositePart Part)> GetNeededEntries(
            InputData inputData, IReadOnlyList<string> schemeDeviceLayouts, ReadOnlyArray<InputBinding> bindings, InputBinding bindingMask, int startIndex, int count)
        {
            List<(string, string, CompositePart)> needed = new();

            for (int i = startIndex; i < startIndex + count; i++)
            {
                InputBinding binding = bindings[i];
                if (bindingMask.Matches(binding) && ControlPath.TryParse(binding.effectivePath, out ControlPath controlPath))
                {
                    needed.Add((GetDisplayLayoutName(inputData, schemeDeviceLayouts, controlPath.DeviceLayoutName), controlPath.PathOnDevice, GetCompositePart(binding)));
                }
            }

            return needed;
        }

        internal static IReadOnlyList<string> GetSchemeDeviceLayouts(InputAction action, ControlSchemeId controlSchemeId)
        {
            List<string> layouts = new();
            InputControlScheme? controlScheme = action?.actionMap?.asset?.FindControlScheme(controlSchemeId.Name);
            if (controlScheme == null)
            {
                return layouts;
            }

            foreach (InputControlScheme.DeviceRequirement requirement in controlScheme.Value.deviceRequirements)
            {
                string layout = InputControlPath.TryGetDeviceLayout(requirement.controlPath);
                if (!string.IsNullOrEmpty(layout))
                {
                    layouts.Add(layout.Trim('<', '>'));
                }
            }

            return layouts;
        }

        private static string GetDisplayLayoutName(InputData inputData, IReadOnlyList<string> schemeDeviceLayouts, string bindingDeviceLayoutName)
        {
            if (schemeDeviceLayouts == null)
            {
                return bindingDeviceLayoutName;
            }

            foreach (string schemeDeviceLayout in schemeDeviceLayouts)
            {
                if (schemeDeviceLayout != bindingDeviceLayoutName &&
                    InputSystem.IsFirstLayoutBasedOnSecond(schemeDeviceLayout, bindingDeviceLayoutName) &&
                    GetBindingDataReference(inputData, schemeDeviceLayout) != null)
                {
                    return schemeDeviceLayout;
                }
            }

            return bindingDeviceLayoutName;
        }

        /// <summary>
        /// The entry for a control whose device data is already loaded, recorded so it can be given back.
        /// </summary>
        internal static BindingInfo TakeLoadedBindingInfo(BindingData bindingData, string pathOnDevice, List<AssetReference> held)
        {
            return bindingData == null ? null : AcquireBindingInfo(bindingData, pathOnDevice, held);
        }

        /// <summary>The reference to a device's binding data, without loading it.</summary>
        internal static AssetReference GetBindingDataReference(InputData inputData, string deviceLayoutName)
        {
            AssetReference reference = inputData.GetBindingData(deviceLayoutName);
            return reference != null && reference.RuntimeKeyIsValid() ? reference : null;
        }

        /// <summary>
        /// A device's binding data, loaded and recorded so it can be given back later. Null when the
        /// device has no data to display its controls with.
        /// </summary>
        private static BindingData AcquireBindingData(InputData inputData, string deviceLayoutName, List<AssetReference> held)
        {
            AssetReference reference = inputData.GetBindingData(deviceLayoutName);
            if (reference == null || !reference.RuntimeKeyIsValid())
            {
                ISWDebug.LogWarning($"Device {deviceLayoutName} has no {nameof(BindingData)} and cannot produce display names/sprites!");
                return null;
            }

            BindingData bindingData = BindingDataCache.Acquire<BindingData>(reference);
            if (bindingData == null)
            {
                return null;
            }

            held.Add(reference);
            return bindingData;
        }

        /// <summary>
        /// One control's entry, loaded and recorded so it can be given back later. Null when the device
        /// has no entry for that control.
        /// </summary>
        private static BindingInfo AcquireBindingInfo(BindingData bindingData, string pathOnDevice, List<AssetReference> held)
        {
            if (!bindingData.TryGetBindingReference(pathOnDevice, out AssetReference reference) ||
                reference == null || !reference.RuntimeKeyIsValid())
            {
                return null;
            }

            BindingInfo bindingInfo = BindingDataCache.Acquire<BindingInfo>(reference);
            if (bindingInfo == null)
            {
                return null;
            }

            held.Add(reference);
            return bindingInfo;
        }

        /// <summary>
        /// A control path split at the device, e.g. "&lt;Keyboard&gt;/escape" into "Keyboard" and "escape".
        /// Binding data is keyed by the part after the device, since that part is all a device's own data
        /// needs to describe.
        /// </summary>
        private readonly struct ControlPath
        {
            internal string DeviceLayoutName { get; }
            internal string PathOnDevice { get; }

            private ControlPath(string deviceLayoutName, string pathOnDevice)
            {
                DeviceLayoutName = deviceLayoutName;
                PathOnDevice = pathOnDevice;
            }

            internal static bool TryParse(string effectivePath, out ControlPath controlPath)
            {
                string deviceLayoutName = InputControlPath.TryGetDeviceLayout(effectivePath);
                int deviceEndIndex = effectivePath.IndexOf('>');

                if (string.IsNullOrEmpty(deviceLayoutName) || deviceEndIndex < 0 || deviceEndIndex + 2 > effectivePath.Length)
                {
                    controlPath = default;
                    return false;
                }

                controlPath = new ControlPath(deviceLayoutName.Trim('<', '>'), effectivePath.Substring(deviceEndIndex + 2));
                return true;
            }
        }
    }
}
