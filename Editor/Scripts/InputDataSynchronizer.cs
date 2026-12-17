using System.Collections.Generic;
using System.IO;
using NPTP.InputSystemWrapper.Bindings;
using NPTP.InputSystemWrapper.Data;
using NPTP.InputSystemWrapper.Enums;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
#if ISW_LOCALIZATION
using UnityEditor.Localization;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;
#endif

namespace NPTP.InputSystemWrapper.Editor
{
    /// <summary>
    /// Bakes the generated fields on <see cref="InputData"/> from the input action asset and the authored
    /// editor-only fields. InputActionReferences become the action IDs a player's cloned asset can resolve.
    /// </summary>
    internal static class InputDataSynchronizer
    {
        /// <summary>The GUID an AssetReference serializes its asset by.</summary>
        private const string ASSET_GUID_FIELD = "m_AssetGUID";

        /// <summary>
        /// Every device layout the input system registers directly under InputDevice, against the family
        /// it stands for. Anything else is derived from one of these, so matching by inheritance puts
        /// every device in a family.
        /// </summary>
        private static readonly (string Layout, ControlSchemeDeviceFamilies Family)[] deviceFamilies =
        {
            ("Pointer", ControlSchemeDeviceFamilies.UsesPointer),
            ("Gamepad", ControlSchemeDeviceFamilies.UsesGamepad),
            ("Keyboard", ControlSchemeDeviceFamilies.UsesKeyboard),
            ("Joystick", ControlSchemeDeviceFamilies.UsesJoystick),
            ("Sensor", ControlSchemeDeviceFamilies.UsesSensor),
            ("TrackedDevice", ControlSchemeDeviceFamilies.UsesTrackedDevice)
        };

        internal static void Synchronize(InputData inputData)
        {
            if (inputData == null)
            {
                return;
            }

            SerializedObject serializedObject = new(inputData);

            SyncControlSchemes(serializedObject, inputData.InputActionAsset);
            SyncDeviceBindingData(serializedObject, inputData.InputActionAsset);
#if ISW_LOCALIZATION
            SyncLocalizedBindingNames(inputData);
#endif
            SyncEventSystemOptions(serializedObject, inputData);
            SyncInputContexts(serializedObject, inputData);
            SyncDefaultsNotSetYet(serializedObject);
            WarnAboutUnknownMapNames(inputData, inputData.InputActionAsset);

            // Saving re-imports the asset, which runs the postprocessor and synchronizes again, so only
            // write when something actually changed or the two would re-trigger each other forever.
            if (!serializedObject.ApplyModifiedPropertiesWithoutUndo())
            {
                return;
            }

            EditorUtility.SetDirty(inputData);
            AssetDatabase.SaveAssetIfDirty(inputData);
            Generation.GenerationReport.Record($"{AssetDatabase.GetAssetPath(inputData)} (synchronized)");
        }

        private static void CopyStringArray(SerializedProperty arrayProperty, string[] source)
        {
            source ??= new string[0];
            arrayProperty.arraySize = source.Length;
            for (int i = 0; i < source.Length; i++)
            {
                arrayProperty.GetArrayElementAtIndex(i).stringValue = source[i];
            }
        }

        /// <summary>
        /// Fill in anything the project's input data leaves empty that the package has a default for. The
        /// package's own asset is referenced, so customizing means assigning one of your own. Anything
        /// already set is left alone.
        /// </summary>
        private static void SyncDefaultsNotSetYet(SerializedObject serializedObject)
        {
            SerializedProperty cursorPrefab = serializedObject.FindProperty(InputData.EDITOR_VirtualMouseCursorPrefabField);
            if (cursorPrefab == null || cursorPrefab.objectReferenceValue != null)
            {
                return;
            }

            InputData packageDefault = Generation.ProjectAssets.FindPackageDefaultInputData();
            if (packageDefault == null || packageDefault.VirtualMouseCursorPrefab == null)
            {
                return;
            }

            cursorPrefab.objectReferenceValue = packageDefault.VirtualMouseCursorPrefab;
        }

        private static void SyncEventSystemOptions(SerializedObject serializedObject, InputData inputData)
        {
            SerializedProperty options = serializedObject.FindProperty(InputData.EDITOR_EventSystemOptionsField);
            options.FindPropertyRelative(EventSystemOptions.EDITOR_MoveRepeatDelayField).floatValue = inputData.MoveRepeatDelay;
            options.FindPropertyRelative(EventSystemOptions.EDITOR_MoveRepeatRateField).floatValue = inputData.MoveRepeatRate;
            options.FindPropertyRelative(EventSystemOptions.EDITOR_DeselectOnBackgroundClickField).boolValue = inputData.DeselectOnBackgroundClick;
            options.FindPropertyRelative(EventSystemOptions.EDITOR_PointerBehaviorField).intValue = (int)inputData.PointerBehavior;
            options.FindPropertyRelative(EventSystemOptions.EDITOR_CursorLockBehaviorField).intValue = (int)inputData.CursorLockBehavior;

            List<(EventSystemActionType, InputActionReference)> defaults = new()
            {
                (EventSystemActionType.Point, inputData.Point),
                (EventSystemActionType.LeftClick, inputData.LeftClick),
                (EventSystemActionType.MiddleClick, inputData.MiddleClick),
                (EventSystemActionType.RightClick, inputData.RightClick),
                (EventSystemActionType.ScrollWheel, inputData.ScrollWheel),
                (EventSystemActionType.Move, inputData.Move),
                (EventSystemActionType.Submit, inputData.Submit),
                (EventSystemActionType.Cancel, inputData.Cancel),
                (EventSystemActionType.TrackedDevicePosition, inputData.TrackedDevicePosition),
                (EventSystemActionType.TrackedDeviceOrientation, inputData.TrackedDeviceOrientation)
            };

            WriteActionBindings(options.FindPropertyRelative(EventSystemOptions.EDITOR_DefaultActionsField), defaults);
        }

        private static void SyncInputContexts(SerializedObject serializedObject, InputData inputData)
        {
            InputContextInfo[] contextInfos = inputData.AuthoredContexts ?? new InputContextInfo[0];
            SerializedProperty contexts = serializedObject.FindProperty(InputData.EDITOR_ContextDefinitionsField);
            contexts.arraySize = contextInfos.Length;

            for (int i = 0; i < contextInfos.Length; i++)
            {
                InputContextInfo contextInfo = contextInfos[i];
                SerializedProperty context = contexts.GetArrayElementAtIndex(i);
                context.FindPropertyRelative(InputContextDefinition.EDITOR_NameField).stringValue = contextInfo.Name;
                context.FindPropertyRelative(InputContextDefinition.EDITOR_EnableKeyboardTextInputField).boolValue = contextInfo.EnableKeyboardTextInput;
                CopyStringArray(context.FindPropertyRelative(InputContextDefinition.EDITOR_ActiveMapNamesField), contextInfo.ActiveMaps);

                List<(EventSystemActionType, InputActionReference)> overrides = new();
                foreach (EventSystemActionSpecification spec in contextInfo.EventSystemActionOverrides)
                    overrides.Add((spec.ActionType, spec.ActionReference));

                WriteActionBindings(context.FindPropertyRelative(InputContextDefinition.EDITOR_EventSystemActionOverridesField), overrides);
            }
        }

        /// <summary>
        /// A context that names an action map the asset does not have enables nothing at runtime, which
        /// looks exactly like input being broken. Usually it means a map was renamed in the asset without
        /// updating the contexts that referenced it.
        /// </summary>
        private static void WarnAboutUnknownMapNames(InputData inputData, InputActionAsset asset)
        {
            if (inputData.AuthoredContexts == null || asset == null)
            {
                return;
            }

            List<string> mapNames = new();
            foreach (InputActionMap map in asset.actionMaps)
            {
                mapNames.Add(map.name);
            }

            foreach (InputContextInfo contextInfo in inputData.AuthoredContexts)
            {
                if (contextInfo.ActiveMaps == null)
                {
                    continue;
                }

                foreach (string activeMap in contextInfo.ActiveMaps)
                {
                    if (!mapNames.Contains(activeMap))
                    {
                        ISWDebug.LogWarning($"Input context '{contextInfo.Name}' lists active map '{activeMap}', which does not exist in " +
                                            $"{asset.name}. No maps will be enabled for it. Available maps: {string.Join(", ", mapNames)}.");
                    }
                }
            }

            foreach (InputContextInfo contextInfo in inputData.AuthoredContexts)
            {
                if (contextInfo.ActiveMaps == null || contextInfo.ActiveMaps.Length == 0)
                {
                    ISWDebug.LogWarning($"Input context '{contextInfo.Name}' has no active maps, so no input will be received while it is set.");
                }
            }
        }

        private static void WriteActionBindings(SerializedProperty bindings, List<(EventSystemActionType ActionType, InputActionReference Reference)> source)
        {
            bindings.arraySize = source.Count;
            for (int i = 0; i < source.Count; i++)
            {
                SerializedProperty binding = bindings.GetArrayElementAtIndex(i);
                binding.FindPropertyRelative(EventSystemActionBinding.EDITOR_ActionTypeField).intValue = (int)source[i].ActionType;
                binding.FindPropertyRelative(EventSystemActionBinding.EDITOR_ActionIDField).stringValue =
                    source[i].Reference == null || source[i].Reference.action == null ? string.Empty : source[i].Reference.action.id.ToString();
            }
        }

        /// <summary>
        /// Rebuild the control scheme list from the asset's control schemes, baking in the device families
        /// each one uses.
        /// </summary>
        private static void SyncControlSchemes(SerializedObject serializedObject, InputActionAsset asset)
        {
            SerializedProperty entries = serializedObject.FindProperty(InputData.EDITOR_ControlSchemesField);

            entries.arraySize = asset == null ? 0 : asset.controlSchemes.Count;
            if (asset == null)
            {
                return;
            }

            for (int i = 0; i < asset.controlSchemes.Count; i++)
            {
                InputControlScheme controlScheme = asset.controlSchemes[i];
                SerializedProperty entry = entries.GetArrayElementAtIndex(i);
                entry.FindPropertyRelative(ControlSchemeDefinition.EDITOR_ControlSchemeNameField).stringValue = controlScheme.name;
                entry.FindPropertyRelative(ControlSchemeDefinition.EDITOR_DeviceFamiliesField).intValue = (int)GetDeviceFamilies(controlScheme);
            }
        }

        /// <summary>
        /// Rebuild the binding data list from every device used by any control scheme, deduplicated: a
        /// device shared by several schemes gets one set of binding data, not one per scheme. Assets the
        /// user has already assigned to a device are kept.
        /// </summary>
        private static void SyncDeviceBindingData(SerializedObject serializedObject, InputActionAsset asset)
        {
            SerializedProperty entries = serializedObject.FindProperty(InputData.EDITOR_DeviceBindingDataField);

            Dictionary<string, string> existingByDevice = new();
            for (int i = 0; i < entries.arraySize; i++)
            {
                SerializedProperty entry = entries.GetArrayElementAtIndex(i);
                string deviceLayoutName = entry.FindPropertyRelative(DeviceBindingData.EDITOR_DeviceLayoutNameField).stringValue;
                if (!string.IsNullOrEmpty(deviceLayoutName))
                {
                    existingByDevice[deviceLayoutName] = GetAssetGuid(entry);
                }
            }

            List<string> deviceLayouts = GetAllDeviceLayouts(asset);
            entries.arraySize = deviceLayouts.Count;

            for (int i = 0; i < deviceLayouts.Count; i++)
            {
                string deviceLayoutName = deviceLayouts[i];
                SerializedProperty entry = entries.GetArrayElementAtIndex(i);
                entry.FindPropertyRelative(DeviceBindingData.EDITOR_DeviceLayoutNameField).stringValue = deviceLayoutName;

                string assetGuid = existingByDevice.GetValueOrDefault(deviceLayoutName);
                if (string.IsNullOrEmpty(assetGuid))
                {
                    assetGuid = GetOrCreateBindingData(deviceLayoutName);
                }

                SetAssetGuid(entry, assetGuid);
                Generation.AddressableSetup.MarkAddressable(assetGuid, deviceLayoutName.AsType());
            }

            PruneOrphanedBindingData(deviceLayouts);
        }

        /// <summary>
        /// Delete the binding data of any device no longer used by a control scheme, along with its
        /// entry assets and their addressable entries. Changing every scheme's devices would otherwise
        /// leave the old ones behind for good, since nothing points at them any more.
        /// </summary>
        private static void PruneOrphanedBindingData(List<string> deviceLayouts)
        {
            HashSet<string> inUse = new();
            foreach (string deviceLayoutName in deviceLayouts) inUse.Add(deviceLayoutName.AsType());

            string bindingDataFolder = Generation.ProjectAssets.GetOrCreateBindingDataFolder();
            foreach (string guid in AssetDatabase.FindAssets($"t:{nameof(BindingData)}", new[] { bindingDataFolder }))
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                string assetName = Path.GetFileNameWithoutExtension(assetPath);
                if (inUse.Contains(assetName))
                {
                    continue;
                }

                DeleteBindingEntryFolder(bindingDataFolder, assetName);

                Generation.AddressableSetup.RemoveAddressable(guid);
                AssetDatabase.DeleteAsset(assetPath);
                Generation.GenerationReport.Record($"{assetPath} (deleted, no control scheme uses this device)");
            }
        }

        /// <summary>
        /// Delete a device's entry assets and the folder holding them, dropping each one's addressable
        /// entry on the way out.
        /// </summary>
        private static void DeleteBindingEntryFolder(string bindingDataFolder, string assetName)
        {
            string folder = bindingDataFolder + "/" + assetName;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            foreach (string entryGuid in AssetDatabase.FindAssets($"t:{nameof(BindingInfo)}", new[] { folder }))
            {
                Generation.AddressableSetup.RemoveAddressable(entryGuid);
            }

            AssetDatabase.DeleteAsset(folder);
            Generation.GenerationReport.Record($"{folder} (deleted with its device's binding data)");
        }

        private static string GetAssetGuid(SerializedProperty entry)
        {
            return entry.FindPropertyRelative(DeviceBindingData.EDITOR_BindingDataField)
                .FindPropertyRelative(ASSET_GUID_FIELD).stringValue;
        }

        private static void SetAssetGuid(SerializedProperty entry, string assetGuid)
        {
            entry.FindPropertyRelative(DeviceBindingData.EDITOR_BindingDataField)
                .FindPropertyRelative(ASSET_GUID_FIELD).stringValue = assetGuid;
        }

        /// <summary>
        /// Every distinct device layout named by any control scheme, in the order first encountered so the
        /// list stays stable between runs.
        /// </summary>
        private static List<string> GetAllDeviceLayouts(InputActionAsset asset)
        {
            List<string> deviceLayouts = new();
            if (asset == null)
            {
                return deviceLayouts;
            }

            foreach (InputControlScheme controlScheme in asset.controlSchemes)
            {
                foreach (string deviceLayout in Generation.DeviceControlPathCatalog.GetRequiredDeviceLayouts(controlScheme))
                {
                    if (!deviceLayouts.Contains(deviceLayout)) deviceLayouts.Add(deviceLayout);
                }
            }

            return deviceLayouts;
        }

#if ISW_LOCALIZATION
        private static void SyncLocalizedBindingNames(InputData inputData)
        {
            LocalizedStringTable bindingNameTable = inputData.BindingNameTable;
            if (bindingNameTable == null || bindingNameTable.IsEmpty)
            {
                return;
            }

            StringTableCollection collection = LocalizationEditorSettings.GetStringTableCollection(bindingNameTable.TableReference);
            if (collection == null)
            {
                Debug.LogWarning($"[ISW] No string table collection found for the binding name table {bindingNameTable.TableReference}.");
                return;
            }

            string bindingDataFolder = Generation.ProjectAssets.GetOrCreateBindingDataFolder();
            foreach (string guid in AssetDatabase.FindAssets($"t:{nameof(BindingInfo)}", new[] { bindingDataFolder }))
            {
                BindingInfo bindingInfo = AssetDatabase.LoadAssetAtPath<BindingInfo>(AssetDatabase.GUIDToAssetPath(guid));
                string key = bindingInfo == null ? null : bindingInfo.EDITOR_LocalizationKey;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                SharedTableData.SharedTableEntry entry = collection.SharedData.GetEntry(key);
                if (entry == null)
                {
                    entry = collection.SharedData.AddKey(key);
                    EditorUtility.SetDirty(collection.SharedData);
                }

                foreach (StringTable stringTable in collection.StringTables)
                {
                    if (stringTable.GetEntry(entry.Id) == null)
                    {
                        stringTable.AddEntry(entry.Id, bindingInfo.EDITOR_DefaultDisplayName);
                        EditorUtility.SetDirty(stringTable);
                    }
                }

                if (!bindingInfo.EDITOR_HasLocalizedDisplayName)
                {
                    bindingInfo.EDITOR_SetLocalizedDisplayName(new LocalizedString(collection.TableCollectionNameReference, entry.Id));
                    EditorUtility.SetDirty(bindingInfo);
                }
            }
        }
#endif

        private static string GetFamilyLayout(string deviceLayoutName)
        {
            foreach ((string familyLayout, ControlSchemeDeviceFamilies _) in deviceFamilies)
            {
                if (InputSystem.IsFirstLayoutBasedOnSecond(deviceLayoutName, familyLayout))
                {
                    return familyLayout;
                }
            }

            return null;
        }

        /// <summary>
        /// The binding data asset for a device that has none assigned yet. An existing asset named after
        /// the device is reused; otherwise one is created, populated with every control that device can
        /// produce so it is useful before anyone edits it.
        /// </summary>
        private static string GetOrCreateBindingData(string deviceLayoutName)
        {
            string assetName = deviceLayoutName.AsType();

            string bindingDataFolder = Generation.ProjectAssets.GetOrCreateBindingDataFolder();
            string expectedPath = $"{bindingDataFolder}/{assetName}.asset";

            if (!Generation.ProjectAssets.TryFindProjectAsset(assetName, out BindingData existing))
            {
                existing = ScriptableObject.CreateInstance<BindingData>();
                AssetDatabase.CreateAsset(existing, expectedPath);
                Generation.GenerationReport.Record($"{expectedPath} (created for device '{deviceLayoutName}')");
            }
            else
            {
                MoveIfElsewhere(existing, expectedPath);
            }

            SyncBindingEntries(existing, deviceLayoutName, assetName);
            EditorUtility.SetDirty(existing);

            return AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(existing));
        }

        /// <summary>
        /// Bring an asset from a previous layout to where it belongs now, so the folder move does not
        /// leave binding data behind in Resources.
        /// </summary>
        private static void MoveIfElsewhere(BindingData bindingData, string expectedPath)
        {
            string currentPath = AssetDatabase.GetAssetPath(bindingData);
            if (currentPath == expectedPath)
            {
                return;
            }

            string error = AssetDatabase.MoveAsset(currentPath, expectedPath);
            if (string.IsNullOrEmpty(error))
            {
                Generation.GenerationReport.Record($"{currentPath} (moved to {expectedPath})");
                return;
            }

            ISWDebug.LogWarning($"Could not move {currentPath} to {expectedPath}: {error}");
        }

        /// <summary>
        /// Give a device an entry asset per control path, in a folder named for its binding data. Each is
        /// addressable in its own right, so a screen loads only the bindings it shows.
        /// </summary>
        private static void SyncBindingEntries(BindingData bindingData, string deviceLayoutName, string assetName)
        {
            string folder = Generation.ProjectAssets.GetOrCreateBindingEntryFolder(assetName);
            HashSet<string> currentPaths = new();

            foreach (string controlPath in Generation.DeviceControlPathCatalog.GetControlPaths(deviceLayoutName))
            {
                currentPaths.Add(controlPath);

                // Qualified by device, so a key names one control across the whole project: two gamepads
                // can have their own name for the same path.
                string address = $"{deviceLayoutName}/{controlPath}";
                string entryGuid = GetOrCreateBindingInfo(folder, controlPath, address,
                    Generation.ControlPathDisplayName.FromDeviceControl(deviceLayoutName, GetFamilyLayout(deviceLayoutName), controlPath));

                bindingData.EDITOR_SetBinding(controlPath, entryGuid);
                Generation.AddressableSetup.MarkAddressable(entryGuid, address);
            }

            // A control the device no longer has leaves its key behind, which would resolve to nothing,
            // and its asset behind, which nothing would point at.
            foreach (string stalePath in new List<string>(bindingData.EDITOR_ControlPaths))
            {
                if (currentPaths.Contains(stalePath))
                {
                    continue;
                }

                bindingData.EDITOR_RemoveBinding(stalePath);
                DeleteBindingInfo(folder, stalePath);
            }
        }

        /// <summary>
        /// Names a binding entry's asset file after its control path. Paths nest with slashes, which a
        /// file name cannot contain, so those become underscores: "leftStick/x" is stored as
        /// "leftStick_x".
        /// </summary>
        private static string ToAssetName(string controlPath)
        {
            return string.IsNullOrEmpty(controlPath) ? "Unnamed" : controlPath.Replace('/', '_');
        }

        private static void DeleteBindingInfo(string folder, string controlPath)
        {
            string assetPath = $"{folder}/{ToAssetName(controlPath)}.asset";
            if (AssetDatabase.LoadAssetAtPath<BindingInfo>(assetPath) == null)
            {
                return;
            }

            Generation.AddressableSetup.RemoveAddressable(AssetDatabase.AssetPathToGUID(assetPath));
            AssetDatabase.DeleteAsset(assetPath);
            Generation.GenerationReport.Record($"{assetPath} (deleted, device no longer has this control)");
        }

        /// <summary>
        /// One control's entry asset, created if it is not there yet and topped up if it is missing
        /// anything. Whatever has been authored on an existing entry is left as it is.
        /// </summary>
        private static string GetOrCreateBindingInfo(string folder, string controlPath, string address, string defaultDisplayName)
        {
            string assetPath = $"{folder}/{ToAssetName(controlPath)}.asset";
            BindingInfo bindingInfo = AssetDatabase.LoadAssetAtPath<BindingInfo>(assetPath);

            if (bindingInfo == null)
            {
                bindingInfo = ScriptableObject.CreateInstance<BindingInfo>();
                bindingInfo.EDITOR_FillBlanks(address, defaultDisplayName);
                AssetDatabase.CreateAsset(bindingInfo, assetPath);
                Generation.GenerationReport.Record($"{assetPath} (created for control '{controlPath}')");
            }
            else if (bindingInfo.EDITOR_FillBlanks(address, defaultDisplayName))
            {
                EditorUtility.SetDirty(bindingInfo);
            }

            return AssetDatabase.AssetPathToGUID(assetPath);
        }

        /// <summary>
        /// Which device families a control scheme uses, taken from the devices it requires. A scheme can
        /// use several at once, e.g. one requiring a keyboard and a mouse.
        /// </summary>
        private static ControlSchemeDeviceFamilies GetDeviceFamilies(InputControlScheme controlScheme)
        {
            ControlSchemeDeviceFamilies used = ControlSchemeDeviceFamilies.Undefined;

            foreach (string layout in Generation.DeviceControlPathCatalog.GetRequiredDeviceLayouts(controlScheme))
            {
                foreach ((string familyLayout, ControlSchemeDeviceFamilies family) in deviceFamilies)
                {
                    if (InputSystem.IsFirstLayoutBasedOnSecond(layout, familyLayout)) used |= family;
                }
            }

            return used;
        }
    }
}
