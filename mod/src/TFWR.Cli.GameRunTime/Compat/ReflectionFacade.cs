using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using TFWR.Cli.GameRunTime.Core;
using UnityEngine;

namespace TFWR.Cli.GameRunTime.Compat
{
    /// <summary>
    /// All game and Unity reflection lives here. Bindings are resolved once at
    /// startup and cached; missing bindings become compat warnings instead of
    /// crashing the plugin.
    /// </summary>
    public sealed class ReflectionFacade
    {
        private readonly ManualLogSource _log;
        private readonly List<WarningInfo> _warnings = new List<WarningInfo>();
        private readonly object _warningLock = new object();
        private bool _initialized;

        private Type _mainSimType;
        private Type _workspaceType;
        private Type _codeWindowType;
        private Type _windowType;
        private Type _saverType;
        private Type _optionHolderType;
        private Type _localizerType;
        private Type _steamAppsType;
        private Type _simulationType;
        private Type _farmType;
        private Type _droneType;
        private Type _hatType;
        private Type _hatSoType;
        private Type _loggerType;
        private Type _itemBlockType;
        private Type _stringIdsType;
        private Type _resourceManagerType;
        private Type _unlockSoType;
        private Type _durationType;
        private Type _codeUtilitiesType;
        private Type _nodeType;
        private Type _programStateType;
        private Type _loggerOutputChangedType;
        private Type _gridManagerType;
        private Type _groundSoType;
        private Type _growableType;
        private Type _itemSoType;
        private Type _entitySoType;
        private Type _builtinFunctionsType;
        private Type _pyFunctionType;
        private Type _functionNodeType;

        private PropertyInfo _mainSimInst;
        private FieldInfo _workspaceField;
        private FieldInfo _codeWindowsField;
        private PropertyInfo _codeWindowCodeInputProperty;
        private FieldInfo _codeWindowCodeInputField;
        private PropertyInfo _codeInputTextProperty;
        private FieldInfo _codeWindowIsExecutingField;
        private FieldInfo _codeWindowFileNameField;
        private FieldInfo _codeWindowErrorStringField;
        private FieldInfo _codeWindowErrorStartIndexField;
        private FieldInfo _menuField;
        private FieldInfo _menuGameObjectField;
        private FieldInfo _simField;
        private FieldInfo _lockSimulationField;
        private FieldInfo _activeCodeWindowField;
        private FieldInfo _loggerField;
        private FieldInfo _farmField;
        private FieldInfo _dronesField;
        private MemberInfo _farmGridMember;
        private MemberInfo _gridWorldSizeMember;
        private MemberInfo _gridCellsMember;
        private MemberInfo _gridCellEntityMember;
        private MemberInfo _gridCellWaterMember;
        private MemberInfo _gridCellDepthMember;
        private MemberInfo _gridGroundDataMember;
        private MemberInfo _groundDataSizeXyMember;
        private MemberInfo _groundChunkStartingDepthMember;
        private MemberInfo _groundChunkTilesMember;
        private MemberInfo _groundGroundSoMember;
        private MemberInfo _groundSoObjectNameMember;
        private MemberInfo _entityObjectSoMember;
        private MemberInfo _entitySoObjectNameMember;
        private MemberInfo _entityHarvestableMember;
        private MemberInfo _growableGrownPercentMember;
        private MemberInfo _growableHarvestableMember;
        private MethodInfo _groundDataChunkAtMethod;
        private FieldInfo _hasErrorField;
        private FieldInfo _loggerOutputField;
        private FieldInfo _itemsField;
        private FieldInfo _unlockNameField;
        private FieldInfo _unlockParentField;
        private FieldInfo _unlockMaxLevelField;
        private FieldInfo _unlockDlcField;
        private MemberInfo _unlockDocsMember;
        private MemberInfo _unlockAdditionalRequirementMember;
        private MemberInfo _additionalRequirementNameMember;
        private MemberInfo _additionalRequirementLevelMember;
        private FieldInfo _unlockDescriptionField;
        private FieldInfo _unlockCostField;
        private FieldInfo _unlockMultiCostField;
        private FieldInfo _itemNameField;
        private FieldInfo _itemDescriptionField;
        private FieldInfo _itemDocsField;
        private FieldInfo _itemDlcField;
        private FieldInfo _itemIdField;
        private FieldInfo _itemEnabledField;
        private FieldInfo _itemPriorityField;
        private FieldInfo _entityNameField;
        private FieldInfo _entityDescriptionField;
        private FieldInfo _entityDocsField;
        private FieldInfo _entityDlcField;
        private FieldInfo _entityCanBePlantedField;
        private FieldInfo _entityCanBeOverplantedField;
        private FieldInfo _entityCanBeSwappedField;
        private FieldInfo _entityMeanGrowTimeField;
        private FieldInfo _entityGrowTimeDeviationField;
        private FieldInfo _entityPlaceableOnField;
        private FieldInfo _entityDropItemField;
        private FieldInfo _entityDropAmountField;
        private FieldInfo _groundNameField;
        private FieldInfo _groundDescriptionField;
        private FieldInfo _groundDocsField;
        private FieldInfo _groundDlcField;
        private FieldInfo _groundAllowedToPlaceManuallyField;
        private FieldInfo _groundIsTillableField;
        private FieldInfo _groundIsPushableField;
        private FieldInfo _groundDropItemField;
        private FieldInfo _groundDropAmountField;
        private FieldInfo _groundMaxHardnessField;
        private FieldInfo _groundStabilityField;
        private PropertyInfo _builtinFunctionsProperty;
        private PropertyInfo _builtinMethodsProperty;
        private FieldInfo _pyFunctionSyntaxTreeField;
        private FieldInfo _functionNodeParamNamesField;
        private FieldInfo _dronePosField;
        private FieldInfo _droneDepthField;
        private FieldInfo _droneHatField;
        private FieldInfo _droneStateField;
        private FieldInfo _hatNameField;
        private PropertyInfo _hatSoProperty;
        private PropertyInfo _speedFactorProperty;
        private PropertyInfo _simulationPausedProperty;
        private PropertyInfo _stepByStepModeProperty;
        private MethodInfo _changeExecutionSpeedMethod;
        private MethodInfo _maxSpeedFactorMethod;
        private MethodInfo _mainSimNextExecutionStepMethod;
        private PropertyInfo _droneIdProperty;
        private PropertyInfo _durationSecondsProperty;
        private MethodInfo _isExecutingMethod;
        private MethodInfo _isSimulatingMethod;
        private MethodInfo _isPausedMethod;
        private MethodInfo _getInventoryMethod;
        private MethodInfo _getUnlocksMethod;
        private MethodInfo _getUnlockCostMethod;
        private MethodInfo _unlockOrUpgradeMethod;
        private MethodInfo _getUnlockMethod;
        private MethodInfo _getAllUnlocksMethod;
        private MethodInfo _getAllItemsMethod;
        private MethodInfo _getAllEntitiesMethod;
        private MethodInfo _getAllGroundsMethod;
        private MethodInfo _localizerLocalizeMethod;
        private MethodInfo _itemBlockContainsMethod;
        private MethodInfo _getUnlockedKeywordsMethod;
        private MethodInfo _getCurrentTimeMethod;
        private MethodInfo _getWorldSizeMethod;
        private MethodInfo _getOutputStringMethod;
        private MethodInfo _clearLoggerMethod;
        private MethodInfo _loggerAddOutputChangedMethod;
        private MethodInfo _loggerRemoveOutputChangedMethod;
        private MethodInfo _loggerLogErrorMethod;
        private MethodInfo _loggerLogWarningMethod;
        private MethodInfo _loggerWriteLogMethod;
        private MethodInfo _startMainExecutionMethod;
        private MethodInfo _stopMainExecutionMethod;
        private MethodInfo _getItemNameMethod;
        private MethodInfo _removeSyntaxTagsMethod;
        private MethodInfo _openCodeWindowMethod;
        private MethodInfo _applyExternalCodeMethod;
        private MethodInfo _parseMethod;
        private MethodInfo _closeMethod;
        private MethodInfo _getPathOfSaveDirectoryMethod;
        private MethodInfo _optionGetStringMethod;
        private PropertyInfo _localizerLangProperty;
        private MethodInfo _steamGetAppBuildIdMethod;

        private string _cachedGameBuild;
        private bool _gameBuildFailureLogged;

        public ReflectionFacade(ManualLogSource log)
        {
            if (log == null)
            {
                throw new ArgumentNullException("log");
            }

            _log = log;
        }

        public IList<WarningInfo> Warnings
        {
            get
            {
                lock (_warningLock)
                {
                    return new List<WarningInfo>(_warnings);
                }
            }
        }

        public bool CanUseFiles
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _workspaceType != null &&
                       _workspaceField != null &&
                       _codeWindowsField != null &&
                       _codeWindowType != null &&
                       _menuField != null &&
                       _menuGameObjectField != null &&
                       _optionGetStringMethod != null &&
                       _getPathOfSaveDirectoryMethod != null;
            }
        }

        public bool CanRefresh
        {
            get
            {
                return CanUseFiles &&
                       _isExecutingMethod != null &&
                       _isSimulatingMethod != null &&
                       _openCodeWindowMethod != null &&
                       _applyExternalCodeMethod != null &&
                       _parseMethod != null &&
                       _windowType != null &&
                       _closeMethod != null;
            }
        }

        public bool CanReadLiveFile
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _workspaceField != null &&
                       _codeWindowsField != null &&
                       (_codeWindowCodeInputProperty != null || _codeWindowCodeInputField != null) &&
                       _codeInputTextProperty != null &&
                       _codeWindowIsExecutingField != null;
            }
        }

        public bool CanState
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _lockSimulationField != null &&
                       _getWorldSizeMethod != null &&
                       _getInventoryMethod != null &&
                       _getUnlocksMethod != null &&
                       _getCurrentTimeMethod != null &&
                       _isExecutingMethod != null &&
                       _isPausedMethod != null &&
                       _isSimulatingMethod != null;
            }
        }

        public bool CanReadGameTime
        {
            get
            {
                return _getCurrentTimeMethod != null && _durationSecondsProperty != null;
            }
        }

        public bool CanGrid
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _lockSimulationField != null &&
                       _farmField != null &&
                       _farmGridMember != null &&
                       _gridManagerType != null &&
                       _gridWorldSizeMember != null &&
                       _gridCellsMember != null &&
                       _gridCellEntityMember != null &&
                       _gridCellWaterMember != null &&
                       _gridCellDepthMember != null &&
                       _gridGroundDataMember != null &&
                       _groundDataSizeXyMember != null &&
                       _groundDataChunkAtMethod != null &&
                       _groundChunkStartingDepthMember != null &&
                       _groundChunkTilesMember != null &&
                       _groundGroundSoMember != null &&
                       _groundSoObjectNameMember != null &&
                       _entityObjectSoMember != null &&
                       _entitySoObjectNameMember != null;
            }
        }

        public bool CanPause
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _simulationPausedProperty != null &&
                       _isExecutingMethod != null &&
                       _isPausedMethod != null;
            }
        }

        public bool CanStep
        {
            get
            {
                // The bindings exist on this build, but single-step does not
                // advance the simulation reliably after an external /pause.
                // Keep the capability false rather than pretending to step.
                return false;
            }
        }

        public bool CanSpeed
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _farmField != null &&
                       _changeExecutionSpeedMethod != null &&
                       _maxSpeedFactorMethod != null;
            }
        }

        public bool CanValidate
        {
            get
            {
                return CanUseFiles &&
                       _parseMethod != null &&
                       _codeWindowErrorStringField != null &&
                       _codeWindowErrorStartIndexField != null &&
                       CanReadLiveFile;
            }
        }

        public bool CanRun
        {
            get
            {
                return CanUseFiles &&
                       _parseMethod != null &&
                       _startMainExecutionMethod != null &&
                       _stopMainExecutionMethod != null &&
                       _isExecutingMethod != null &&
                       _isPausedMethod != null &&
                       _isSimulatingMethod != null &&
                       _loggerField != null &&
                       (_loggerOutputField != null || _getOutputStringMethod != null);
            }
        }

        public bool CanReadLastError
        {
            get { return _getOutputStringMethod != null || _codeWindowErrorStringField != null; }
        }

        public bool CanUnlock
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _isExecutingMethod != null &&
                       _isSimulatingMethod != null &&
                       _getInventoryMethod != null &&
                       _getUnlocksMethod != null &&
                       _getUnlockCostMethod != null &&
                       _unlockOrUpgradeMethod != null &&
                       _getUnlockMethod != null &&
                       _getAllUnlocksMethod != null &&
                       _localizerLocalizeMethod != null &&
                       _unlockNameField != null &&
                       _unlockMaxLevelField != null &&
                       _unlockDlcField != null &&
                       _itemsField != null &&
                       _getItemNameMethod != null &&
                       _itemBlockContainsMethod != null;
            }
        }

        public bool CanProgress
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _simField != null &&
                       _lockSimulationField != null &&
                       _isExecutingMethod != null &&
                       _isPausedMethod != null &&
                       _isSimulatingMethod != null &&
                       _getInventoryMethod != null &&
                       _getUnlocksMethod != null &&
                       _getUnlockCostMethod != null &&
                       _getAllUnlocksMethod != null &&
                       _unlockNameField != null &&
                       _unlockMaxLevelField != null &&
                       _unlockDlcField != null &&
                       _itemsField != null &&
                       _getItemNameMethod != null &&
                       _itemBlockContainsMethod != null;
            }
        }

        public bool CanRules
        {
            get
            {
                return _mainSimType != null &&
                       _mainSimInst != null &&
                       _getUnlocksMethod != null &&
                       _getAllItemsMethod != null &&
                       _getAllEntitiesMethod != null &&
                       _getAllGroundsMethod != null &&
                       _getAllUnlocksMethod != null &&
                       _itemsField != null &&
                       _getItemNameMethod != null &&
                       _localizerLocalizeMethod != null &&
                       _unlockNameField != null &&
                       _unlockDescriptionField != null &&
                       _unlockParentField != null &&
                       _unlockMaxLevelField != null &&
                       _unlockDlcField != null &&
                       _unlockDocsMember != null &&
                       _unlockCostField != null &&
                       _unlockMultiCostField != null &&
                       _unlockAdditionalRequirementMember != null &&
                       _itemNameField != null &&
                       _itemDescriptionField != null &&
                       _itemDocsField != null &&
                       _itemDlcField != null &&
                       _itemIdField != null &&
                       _itemEnabledField != null &&
                       _itemPriorityField != null &&
                       _entityNameField != null &&
                       _entityDescriptionField != null &&
                       _entityDocsField != null &&
                       _entityDlcField != null &&
                       _entityCanBePlantedField != null &&
                       _entityCanBeOverplantedField != null &&
                       _entityCanBeSwappedField != null &&
                       _entityMeanGrowTimeField != null &&
                       _entityGrowTimeDeviationField != null &&
                       _entityPlaceableOnField != null &&
                       _entityDropItemField != null &&
                       _entityDropAmountField != null &&
                       _groundNameField != null &&
                       _groundDescriptionField != null &&
                       _groundDocsField != null &&
                       _groundDlcField != null &&
                       _groundAllowedToPlaceManuallyField != null &&
                       _groundIsTillableField != null &&
                       _groundIsPushableField != null &&
                       _groundDropItemField != null &&
                       _groundDropAmountField != null &&
                       _groundMaxHardnessField != null &&
                       _groundStabilityField != null &&
                       _builtinFunctionsProperty != null &&
                       _builtinMethodsProperty != null &&
                       _pyFunctionSyntaxTreeField != null &&
                       _functionNodeParamNamesField != null;
            }
        }

        public void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;

            _mainSimType = FindType("MainSim", "Core");
            _workspaceType = FindType("Workspace", "Core");
            _codeWindowType = FindType("CodeWindow", "Core");
            _windowType = FindType("Window", "Core");
            _saverType = FindType("Saver", "Core");
            _optionHolderType = FindType("OptionHolder", "Utils");
            _localizerType = FindType("Localizer", "Utils");
            _steamAppsType = FindType("Steamworks.SteamApps", "com.rlabrecque.steamworks.net");
            _simulationType = FindType("Simulation", "Core");
            _farmType = FindType("Farm", "Core");
            _droneType = FindType("Drone", "Core");
            _hatType = FindType("Hat", "Core");
            _hatSoType = FindType("HatSO", "Core");
            _loggerType = FindType("Logger", "Core");
            _itemBlockType = FindType("ItemBlock", "Utils");
            _stringIdsType = FindType("StringIds", "Utils");
            _resourceManagerType = FindType("ResourceManager", "Core");
            _unlockSoType = FindType("UnlockSO", "Core");
            _durationType = FindType("Duration", "Utils");
            _codeUtilitiesType = FindType("CodeUtilities", "Utils");
            _nodeType = FindType("Node", "Core");
            _programStateType = FindType("ProgramState", "Core");
            _gridManagerType = FindType("GridManager", "Core");
            _groundSoType = FindType("GroundSO", "Core");
            _growableType = FindType("Growable", "Core");
            _itemSoType = FindType("ItemSO", "Utils");
            _entitySoType = FindType("EntitySO", "Core");
            _builtinFunctionsType = FindType("BuiltinFunctions", "Core");
            _pyFunctionType = FindType("PyFunction", "Core");
            _functionNodeType = FindType("FunctionNode", "Core");

            RequireType(_mainSimType, "Core", "MainSim");
            RequireType(_workspaceType, "Core", "Workspace");
            RequireType(_codeWindowType, "Core", "CodeWindow");
            RequireType(_windowType, "Core", "Window");
            RequireType(_saverType, "Core", "Saver");
            RequireType(_optionHolderType, "Utils", "OptionHolder");
            RequireType(_localizerType, "Utils", "Localizer");
            RequireType(_steamAppsType, "com.rlabrecque.steamworks.net", "Steamworks.SteamApps");
            RequireType(_simulationType, "Core", "Simulation");
            RequireType(_farmType, "Core", "Farm");
            RequireType(_droneType, "Core", "Drone");
            RequireType(_hatType, "Core", "Hat");
            RequireType(_hatSoType, "Core", "HatSO");
            RequireType(_loggerType, "Core", "Logger");
            RequireType(_itemBlockType, "Utils", "ItemBlock");
            RequireType(_stringIdsType, "Utils", "StringIds");
            RequireType(_resourceManagerType, "Core", "ResourceManager");
            RequireType(_unlockSoType, "Core", "UnlockSO");
            RequireType(_durationType, "Utils", "Duration");
            RequireType(_codeUtilitiesType, "Utils", "CodeUtilities");
            RequireType(_gridManagerType, "Core", "GridManager");
            RequireType(_groundSoType, "Core", "GroundSO");
            RequireType(_growableType, "Core", "Growable");
            RequireType(_itemSoType, "Utils", "ItemSO");
            RequireType(_entitySoType, "Core", "EntitySO");
            RequireType(_builtinFunctionsType, "Core", "BuiltinFunctions");
            RequireType(_pyFunctionType, "Core", "PyFunction");
            RequireType(_functionNodeType, "Core", "FunctionNode");

            _mainSimInst = ResolveStaticProperty(_mainSimType, "Inst");
            _workspaceField = ResolveField(_mainSimType, "workspace", false);
            _menuField = ResolveField(_mainSimType, "menu", false);
            _simField = ResolveField(_mainSimType, "sim", false);
            _lockSimulationField = ResolveField(_mainSimType, "lockSimulation", false);
            _activeCodeWindowField = ResolveField(_mainSimType, "activeCodeWindow", false);
            _loggerField = ResolveField(_mainSimType, "logger", false);
            _isExecutingMethod = ResolveMethod(_mainSimType, "IsExecuting", Type.EmptyTypes);
            _isSimulatingMethod = ResolveMethod(_mainSimType, "IsSimulating", Type.EmptyTypes);
            _isPausedMethod = ResolveMethod(_mainSimType, "IsPaused", Type.EmptyTypes);
            _getInventoryMethod = ResolveMethod(_mainSimType, "GetInventory", Type.EmptyTypes);
            _getUnlocksMethod = ResolveMethod(_mainSimType, "GetUnlocks", Type.EmptyTypes);
            _getUnlockedKeywordsMethod = ResolveMethod(_mainSimType, "GetUnlockedKeywords", Type.EmptyTypes);
            _getCurrentTimeMethod = ResolveMethod(_mainSimType, "GetCurrentTime", Type.EmptyTypes);
            _getWorldSizeMethod = ResolveMethod(_mainSimType, "GetWorldSize", Type.EmptyTypes);
            _getUnlockCostMethod = ResolveMethod(_mainSimType, "GetUnlockCost", new[] { _unlockSoType });
            _unlockOrUpgradeMethod = ResolveMethod(_mainSimType, "UnlockOrUpgrade", new[] { _unlockSoType });
            _getUnlockMethod = ResolveStaticMethod(_resourceManagerType, "GetUnlock", new[] { typeof(string) });
            _getAllUnlocksMethod = ResolveStaticMethod(_resourceManagerType, "GetAllUnlocks", Type.EmptyTypes);
            _getAllItemsMethod = ResolveStaticMethod(_resourceManagerType, "GetAllItems", Type.EmptyTypes);
            _getAllEntitiesMethod = ResolveStaticMethod(_resourceManagerType, "GetAllEntitites", Type.EmptyTypes);
            _getAllGroundsMethod = ResolveStaticMethod(_resourceManagerType, "GetAllGrounds", Type.EmptyTypes);
            _codeWindowsField = ResolveField(_workspaceType, "codeWindows", false);
            _codeWindowCodeInputProperty = _codeWindowType == null
                ? null
                : _codeWindowType.GetProperty(
                    "CodeInput",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _codeWindowCodeInputField = _codeWindowType == null || _codeWindowCodeInputProperty != null
                ? null
                : _codeWindowType.GetField(
                    "codeInput",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var codeInputType = _codeWindowCodeInputProperty != null
                ? _codeWindowCodeInputProperty.PropertyType
                : (_codeWindowCodeInputField == null ? null : _codeWindowCodeInputField.FieldType);
            if (codeInputType == null)
            {
                if (_codeWindowType != null)
                {
                    AddMissingBinding(_codeWindowType.Name, "CodeInput");
                }
            }
            else
            {
                _codeInputTextProperty = codeInputType.GetProperty(
                    "text",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_codeInputTextProperty == null)
                {
                    AddMissingBinding(codeInputType.Name, "text");
                }
            }
            _openCodeWindowMethod = ResolveMethod(
                _workspaceType,
                "OpenCodeWindow",
                new[] { typeof(string), typeof(string), typeof(Vector2), typeof(Vector2) });
            _applyExternalCodeMethod = ResolveMethod(_codeWindowType, "ApplyExternalCode", new[] { typeof(string) });
            _parseMethod = ResolveMethod(_codeWindowType, "Parse", Type.EmptyTypes);
            _startMainExecutionMethod = ResolveMethod(
                _mainSimType,
                "StartMainExecution",
                new[] { _codeWindowType, _nodeType, typeof(bool) });
            _stopMainExecutionMethod = ResolveMethod(_mainSimType, "StopMainExecution", Type.EmptyTypes);
            _codeWindowIsExecutingField = ResolveField(_codeWindowType, "isExecuting", false);
            _codeWindowFileNameField = ResolveField(_codeWindowType, "fileName", false);
            _codeWindowErrorStringField = ResolveField(_codeWindowType, "errorString", false);
            _codeWindowErrorStartIndexField = ResolveField(_codeWindowType, "errorStartIndex", false);
            _closeMethod = ResolveMethod(_windowType, "Close", Type.EmptyTypes);
            _getPathOfSaveDirectoryMethod = ResolveStaticMethod(_saverType, "GetPathOfSaveDirectory", new[] { typeof(string) });
            _optionGetStringMethod = ResolveStaticMethod(_optionHolderType, "GetString", new[] { typeof(string), typeof(string) });
            _localizerLangProperty = ResolveStaticProperty(_localizerType, "Lang");
            _localizerLocalizeMethod = ResolveStaticMethod(_localizerType, "Localize", new[] { typeof(string) });
            _steamGetAppBuildIdMethod = ResolveStaticMethod(_steamAppsType, "GetAppBuildId", Type.EmptyTypes);

            _farmField = ResolveField(_simulationType, "farm", false);
            _dronesField = ResolveField(_farmType, "drones", false);
            _farmGridMember = ResolveMember(_farmType, "grid");
            _gridWorldSizeMember = ResolveMember(_gridManagerType, "WorldSize");
            _gridCellsMember = ResolveMember(_gridManagerType, "cells");
            ResolveGridCellBindings();
            ResolveGridGroundBindings();
            ResolveGridEntityBindings();
            _hasErrorField = ResolveField(_simulationType, "hasError", false);
            _speedFactorProperty = ResolveProperty(_simulationType, "SpeedFactor");
            _simulationPausedProperty = ResolveProperty(_simulationType, "Paused");
            _changeExecutionSpeedMethod = ResolveMethod(
                _simulationType,
                "ChangeExecutionSpeed",
                new[] { typeof(double) });
            _stepByStepModeProperty = ResolveProperty(_mainSimType, "StepByStepMode");
            _mainSimNextExecutionStepMethod = ResolveMethod(
                _mainSimType,
                "NextExecutionStep",
                Type.EmptyTypes);
            _maxSpeedFactorMethod = ResolveMethod(_farmType, "MaxSpeedFactor", Type.EmptyTypes);
            _itemsField = ResolveField(_itemBlockType, "items", false);
            _itemBlockContainsMethod = ResolveMethod(_itemBlockType, "Contains", new[] { _itemBlockType });
            _unlockNameField = ResolveField(_unlockSoType, "unlockName", false);
            _unlockParentField = ResolveField(_unlockSoType, "parentUnlock", false);
            _unlockMaxLevelField = ResolveField(_unlockSoType, "maxUnlockLevel", false);
            _unlockDlcField = ResolveField(_unlockSoType, "dlc", false);
            _unlockDocsMember = ResolveMember(_unlockSoType, "docs");
            _unlockAdditionalRequirementMember = ResolveMember(
                _unlockSoType,
                "additionalUnlockRequirement");
            _unlockDescriptionField = ResolveField(_unlockSoType, "description", false);
            _unlockCostField = ResolveField(_unlockSoType, "unlockCost", false);
            _unlockMultiCostField = ResolveField(_unlockSoType, "multiUnlockCost", false);
            _itemNameField = ResolveField(_itemSoType, "itemName", false);
            _itemDescriptionField = ResolveField(_itemSoType, "description", false);
            _itemDocsField = ResolveField(_itemSoType, "docs", false);
            _itemDlcField = ResolveField(_itemSoType, "dlc", false);
            _itemIdField = ResolveField(_itemSoType, "itemId", false);
            _itemEnabledField = ResolveField(_itemSoType, "enabled", false);
            _itemPriorityField = ResolveField(_itemSoType, "priority", false);
            _entityNameField = ResolveField(_entitySoType, "objectName", false);
            _entityDescriptionField = ResolveField(_entitySoType, "description", false);
            _entityDocsField = ResolveField(_entitySoType, "docs", false);
            _entityDlcField = ResolveField(_entitySoType, "dlc", false);
            _entityCanBePlantedField = ResolveField(_entitySoType, "canBePlanted", false);
            _entityCanBeOverplantedField = ResolveField(_entitySoType, "canBeOverplanted", false);
            _entityCanBeSwappedField = ResolveField(_entitySoType, "canBeSwapped", false);
            _entityMeanGrowTimeField = ResolveField(_entitySoType, "meanGrowTime", false);
            _entityGrowTimeDeviationField = ResolveField(
                _entitySoType,
                "growTimeDeviationPercent",
                false);
            _entityPlaceableOnField = ResolveField(_entitySoType, "placeableOn", false);
            _entityDropItemField = ResolveField(_entitySoType, "dropItem", false);
            _entityDropAmountField = ResolveField(_entitySoType, "dropAmount", false);
            _groundNameField = ResolveField(_groundSoType, "objectName", false);
            _groundDescriptionField = ResolveField(_groundSoType, "description", false);
            _groundDocsField = ResolveField(_groundSoType, "docs", false);
            _groundDlcField = ResolveField(_groundSoType, "dlc", false);
            _groundAllowedToPlaceManuallyField = ResolveField(
                _groundSoType,
                "allowedToPlaceManually",
                false);
            _groundIsTillableField = ResolveField(_groundSoType, "isTillable", false);
            _groundIsPushableField = ResolveField(_groundSoType, "isPushable", false);
            _groundDropItemField = ResolveField(_groundSoType, "dropItem", false);
            _groundDropAmountField = ResolveField(_groundSoType, "dropAmount", false);
            _groundMaxHardnessField = ResolveField(_groundSoType, "maxHardness", false);
            _groundStabilityField = ResolveField(_groundSoType, "stability", false);
            _builtinFunctionsProperty = ResolveStaticProperty(_builtinFunctionsType, "Functions");
            _builtinMethodsProperty = ResolveStaticProperty(_builtinFunctionsType, "Methods");
            _pyFunctionSyntaxTreeField = ResolveField(_pyFunctionType, "syntaxTree", false);
            _functionNodeParamNamesField = ResolveField(_functionNodeType, "paramNames", false);
            var additionalRequirementType = _unlockAdditionalRequirementMember == null
                ? null
                : GetMemberType(_unlockAdditionalRequirementMember);
            if (additionalRequirementType != null)
            {
                _additionalRequirementNameMember = ResolveMember(additionalRequirementType, "unlockName");
                _additionalRequirementLevelMember = ResolveMember(additionalRequirementType, "level");
            }
            _dronePosField = ResolveField(_droneType, "pos", false);
            _droneDepthField = ResolveField(_droneType, "depth", false);
            _droneHatField = ResolveField(_droneType, "hat", false);
            _droneStateField = ResolveField(_droneType, "droneState", false);
            _droneIdProperty = ResolveProperty(_droneType, "DroneId");
            _hatSoProperty = ResolveProperty(_hatType, "hatSO");
            _hatNameField = ResolveField(_hatSoType, "hatName", false);
            _durationSecondsProperty = ResolveProperty(_durationType, "Seconds");
            _getOutputStringMethod = ResolveMethod(_loggerType, "GetOutputString", Type.EmptyTypes);
            _clearLoggerMethod = ResolveMethod(_loggerType, "Clear", Type.EmptyTypes);
            _loggerOutputField = ResolveField(_loggerType, "output", false);
            _loggerLogErrorMethod = ResolveMethod(
                _loggerType,
                "LogError",
                new[] { typeof(string), _programStateType });
            _loggerLogWarningMethod = ResolveMethod(
                _loggerType,
                "LogWarning",
                new[] { typeof(string), _programStateType });
            _loggerWriteLogMethod = ResolveMethod(
                _loggerType,
                "WriteLog",
                new[] { typeof(string), typeof(bool) });

            _loggerOutputChangedType = _loggerType == null
                ? null
                : _loggerType.GetNestedType("PrintAction", BindingFlags.Public | BindingFlags.NonPublic);
            if (_loggerType != null && _loggerOutputChangedType == null)
            {
                AddMissingBinding(_loggerType.Name, "PrintAction");
            }

            _loggerAddOutputChangedMethod = _loggerOutputChangedType == null
                ? null
                : ResolveMethod(
                    _loggerType,
                    "add_OnOutputChanged",
                    new[] { _loggerOutputChangedType });
            _loggerRemoveOutputChangedMethod = _loggerOutputChangedType == null
                ? null
                : ResolveMethod(
                    _loggerType,
                    "remove_OnOutputChanged",
                    new[] { _loggerOutputChangedType });
            _getItemNameMethod = ResolveStaticMethod(_stringIdsType, "GetItemName", new[] { typeof(int) });
            _removeSyntaxTagsMethod = ResolveStaticMethod(_codeUtilitiesType, "RemoveSyntaxTags", new[] { typeof(string) });

            if (_menuField != null)
            {
                var menuType = _menuField.FieldType;
                _menuGameObjectField = menuType.GetField(
                    "menu",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_menuGameObjectField == null)
                {
                    AddMissingBinding(menuType.Name, "menu");
                }
            }

            foreach (var warning in _warnings)
            {
                _log.LogWarning(warning.Code + ": " + warning.Message);
            }
        }

        public object GetMainSim()
        {
            if (_mainSimInst == null)
            {
                return null;
            }

            try
            {
                return _mainSimInst.GetValue(null, null);
            }
            catch (Exception exception)
            {
                WarnOnce("main_sim_unavailable", "MainSim.Inst could not be read: " + exception.Message);
                return null;
            }
        }

        public object GetWorkspace(object mainSim)
        {
            return GetFieldValue(_workspaceField, mainSim);
        }

        public bool IsExecuting(object mainSim)
        {
            if (_isExecutingMethod == null || mainSim == null)
            {
                return false;
            }

            try
            {
                var value = _isExecutingMethod.Invoke(mainSim, null);
                return value is bool && (bool)value;
            }
            catch (Exception exception)
            {
                WarnOnce("is_executing_unavailable", "MainSim.IsExecuting() failed: " + exception.Message);
                return false;
            }
        }

        public bool IsSimulating(object mainSim)
        {
            if (_isSimulatingMethod == null || mainSim == null)
            {
                return false;
            }

            try
            {
                var value = _isSimulatingMethod.Invoke(mainSim, null);
                return value is bool && (bool)value;
            }
            catch (Exception exception)
            {
                WarnOnce("is_simulating_unavailable", "MainSim.IsSimulating() failed: " + exception.Message);
                return false;
            }
        }

        public bool IsPaused(object mainSim)
        {
            if (_isPausedMethod == null || mainSim == null)
            {
                return false;
            }

            try
            {
                var value = _isPausedMethod.Invoke(mainSim, null);
                return value is bool && (bool)value;
            }
            catch (Exception exception)
            {
                WarnOnce("is_paused_unavailable", "MainSim.IsPaused() failed: " + exception.Message);
                return false;
            }
        }

        public object GetSimulation(object mainSim)
        {
            return GetFieldValue(_simField, mainSim);
        }

        public object GetSimulationLock(object mainSim)
        {
            return GetFieldValue(_lockSimulationField, mainSim);
        }

        public object GetFarm(object simulation)
        {
            return GetFieldValue(_farmField, simulation);
        }

        public object GetGridManager(object farm)
        {
            return GetMemberValue(_farmGridMember, farm);
        }

        public Vector2Int? GetGridWorldSize(object grid)
        {
            if (_gridWorldSizeMember == null)
            {
                return null;
            }

            var value = GetMemberValue(_gridWorldSizeMember, grid);
            if (value is Vector2Int)
            {
                return (Vector2Int)value;
            }

            WarnOnce("grid_world_unavailable", "GridManager.WorldSize did not return a Vector2Int.");
            return null;
        }

        public Array GetGridCells(object grid)
        {
            if (_gridCellsMember == null)
            {
                return null;
            }

            var cells = GetMemberValue(_gridCellsMember, grid) as Array;
            if (cells == null)
            {
                WarnOnce("grid_cells_unavailable", "GridManager.cells could not be read.");
            }

            return cells;
        }

        public object GetGridCell(Array cells, int index)
        {
            if (cells == null || index < 0 || index >= cells.Length)
            {
                return null;
            }

            try
            {
                return cells.GetValue(index);
            }
            catch
            {
                return null;
            }
        }

        public object GetGridCellEntity(object cell)
        {
            return GetMemberValue(_gridCellEntityMember, cell);
        }

        public double? GetGridCellWater(object cell)
        {
            return ReadDoubleMember(_gridCellWaterMember, cell);
        }

        public int? GetGridCellDepth(object cell)
        {
            return ReadIntMember(_gridCellDepthMember, cell);
        }

        public string GetEntityName(object entity)
        {
            if (entity == null)
            {
                return null;
            }

            var objectSo = GetMemberValue(_entityObjectSoMember, entity);
            if (objectSo == null)
            {
                return null;
            }

            var name = GetMemberValue(_entitySoObjectNameMember, objectSo) as string;
            return string.IsNullOrEmpty(name) ? null : name;
        }

        /// <summary>
        /// Growth for Growable entities only; non-growable entities stay null.
        /// </summary>
        public double? GetEntityGrowth(object entity)
        {
            if (entity == null || _growableType == null || !_growableType.IsInstanceOfType(entity))
            {
                return null;
            }

            return ReadDoubleMember(_growableGrownPercentMember, entity);
        }

        /// <summary>
        /// Entity.Harvestable first, then Growable.Harvestable. Unreadable values
        /// stay null instead of being guessed.
        /// </summary>
        public bool? GetEntityHarvestable(object entity)
        {
            if (entity == null)
            {
                return null;
            }

            var value = GetMemberValue(_entityHarvestableMember, entity);
            if (value is bool)
            {
                return (bool)value;
            }

            if (_growableType != null && _growableType.IsInstanceOfType(entity))
            {
                value = GetMemberValue(_growableHarvestableMember, entity);
                if (value is bool)
                {
                    return (bool)value;
                }
            }

            return null;
        }

        /// <summary>
        /// Reads GroundData.ChunkAt(z).tiles[TileIndex]. The game's GroundAt
        /// returns GroundData.Ground by reference and .NET Framework reflection
        /// cannot invoke by-ref return methods, so the chunk array is read
        /// directly with the confirmed index formula.
        /// </summary>
        public string GetGridGroundName(object grid, int x, int y, int z = 0)
        {
            if (_gridGroundDataMember == null || _groundDataChunkAtMethod == null || grid == null)
            {
                return null;
            }

            try
            {
                var groundData = GetMemberValue(_gridGroundDataMember, grid);
                if (groundData == null)
                {
                    return null;
                }

                var sizeValue = GetMemberValue(_groundDataSizeXyMember, groundData);
                if (!(sizeValue is Vector2Int))
                {
                    return null;
                }

                var size = (Vector2Int)sizeValue;
                var chunk = _groundDataChunkAtMethod.Invoke(groundData, new object[] { z });
                if (chunk == null)
                {
                    return null;
                }

                var startingDepth = ReadIntMember(_groundChunkStartingDepthMember, chunk);
                var tiles = GetMemberValue(_groundChunkTilesMember, chunk) as Array;
                if (!startingDepth.HasValue || tiles == null)
                {
                    return null;
                }

                var index = (long)x +
                            (long)size.x *
                            ((long)y + (long)size.y * ((long)z - startingDepth.Value));
                if (index < 0 || index >= tiles.Length)
                {
                    return null;
                }

                var ground = tiles.GetValue((int)index);
                var groundSo = GetMemberValue(_groundGroundSoMember, ground);
                if (groundSo == null)
                {
                    return null;
                }

                var name = GetMemberValue(_groundSoObjectNameMember, groundSo) as string;
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "grid_ground_unavailable",
                    "GroundData.ChunkAt() read failed: " + exception.Message);
                return null;
            }
        }

        public IList GetDrones(object farm)
        {
            return GetFieldValue(_dronesField, farm) as IList;
        }

        public bool HasError(object simulation)
        {
            var value = GetFieldValue(_hasErrorField, simulation);
            return value is bool && (bool)value;
        }

        public double? GetSpeedFactor(object simulation)
        {
            if (_speedFactorProperty == null || simulation == null)
            {
                return null;
            }

            try
            {
                var value = _speedFactorProperty.GetValue(simulation, null);
                if (value is double)
                {
                    return (double)value;
                }
            }
            catch (Exception exception)
            {
                WarnOnce("speed_unavailable", "Simulation.SpeedFactor could not be read: " + exception.Message);
            }

            return null;
        }

        public bool SetPaused(object mainSim, bool paused)
        {
            if (_simulationPausedProperty == null || !_simulationPausedProperty.CanWrite)
            {
                return false;
            }

            var simulation = GetSimulation(mainSim);
            if (simulation == null)
            {
                return false;
            }

            _simulationPausedProperty.SetValue(simulation, paused, null);
            return true;
        }

        public bool? GetStepByStepMode(object mainSim)
        {
            if (_stepByStepModeProperty == null || mainSim == null)
            {
                return null;
            }

            try
            {
                var value = _stepByStepModeProperty.GetValue(mainSim, null);
                return value is bool ? (bool)value : (bool?)null;
            }
            catch (Exception exception)
            {
                WarnOnce("step_mode_unavailable", "MainSim.StepByStepMode could not be read: " + exception.Message);
                return null;
            }
        }

        public bool SetStepByStepMode(object mainSim, bool value)
        {
            if (_stepByStepModeProperty == null || !_stepByStepModeProperty.CanWrite || mainSim == null)
            {
                return false;
            }

            _stepByStepModeProperty.SetValue(mainSim, value, null);
            return true;
        }

        public bool NextExecutionStep(object mainSim)
        {
            if (_mainSimNextExecutionStepMethod == null || mainSim == null)
            {
                return false;
            }

            _mainSimNextExecutionStepMethod.Invoke(mainSim, null);
            return true;
        }

        public bool ChangeExecutionSpeed(object mainSim, double value)
        {
            if (_changeExecutionSpeedMethod == null)
            {
                return false;
            }

            var simulation = GetSimulation(mainSim);
            if (simulation == null)
            {
                return false;
            }

            _changeExecutionSpeedMethod.Invoke(simulation, new object[] { value });
            return true;
        }

        public double? GetMaxSpeedFactor(object mainSim)
        {
            if (_maxSpeedFactorMethod == null)
            {
                return null;
            }

            var simulation = GetSimulation(mainSim);
            var farm = GetFarm(simulation);
            if (farm == null)
            {
                return null;
            }

            try
            {
                var value = _maxSpeedFactorMethod.Invoke(farm, null);
                return value is double ? (double)value : (double?)null;
            }
            catch (Exception exception)
            {
                WarnOnce("max_speed_unavailable", "Farm.MaxSpeedFactor() failed: " + exception.Message);
                return null;
            }
        }

        public double[] GetInventoryValues(object mainSim)
        {
            return GetItemBlockValues(GetInventoryBlock(mainSim));
        }

        public object GetInventoryBlock(object mainSim)
        {
            if (_getInventoryMethod == null || mainSim == null)
            {
                return null;
            }

            try
            {
                return _getInventoryMethod.Invoke(mainSim, null);
            }
            catch (Exception exception)
            {
                WarnOnce("inventory_unavailable", "MainSim.GetInventory() failed: " + exception.Message);
                return null;
            }
        }

        public double[] GetItemBlockValues(object block)
        {
            return GetFieldValue(_itemsField, block) as double[];
        }

        public object GetUnlockCostBlock(object mainSim, object unlock)
        {
            if (_getUnlockCostMethod == null || mainSim == null || unlock == null)
            {
                return null;
            }

            try
            {
                return _getUnlockCostMethod.Invoke(mainSim, new[] { unlock });
            }
            catch (Exception exception)
            {
                WarnOnce("unlock_cost_unavailable", "MainSim.GetUnlockCost() failed: " + exception.Message);
                return null;
            }
        }

        public bool ItemBlockContains(object inventoryBlock, object costBlock)
        {
            if (_itemBlockContainsMethod == null)
            {
                throw new InvalidOperationException("ItemBlock.Contains binding is missing");
            }

            if (inventoryBlock == null)
            {
                throw new InvalidOperationException("The inventory ItemBlock is unavailable");
            }

            try
            {
                var value = _itemBlockContainsMethod.Invoke(
                    inventoryBlock,
                    new[] { costBlock });
                return value is bool && (bool)value;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "ItemBlock.Contains() failed: " + exception.Message,
                    exception);
            }
        }

        public bool UnlockOrUpgrade(object mainSim, object unlock)
        {
            if (_unlockOrUpgradeMethod == null)
            {
                throw new InvalidOperationException("MainSim.UnlockOrUpgrade binding is missing");
            }

            var value = _unlockOrUpgradeMethod.Invoke(mainSim, new[] { unlock });
            return value is bool && (bool)value;
        }

        public IEnumerable GetAllUnlocks()
        {
            if (_getAllUnlocksMethod == null)
            {
                return null;
            }

            try
            {
                return _getAllUnlocksMethod.Invoke(null, null) as IEnumerable;
            }
            catch (Exception exception)
            {
                WarnOnce("unlocks_unavailable", "ResourceManager.GetAllUnlocks() failed: " + exception.Message);
                return null;
            }
        }

        public IEnumerable GetAllItems()
        {
            return InvokeStaticEnumerable(_getAllItemsMethod, "items");
        }

        public IEnumerable GetAllEntities()
        {
            return InvokeStaticEnumerable(_getAllEntitiesMethod, "entities");
        }

        public IEnumerable GetAllGrounds()
        {
            return InvokeStaticEnumerable(_getAllGroundsMethod, "grounds");
        }

        private IEnumerable InvokeStaticEnumerable(MethodInfo method, string name)
        {
            if (method == null)
            {
                return null;
            }

            try
            {
                return method.Invoke(null, null) as IEnumerable;
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "rules_" + name + "_unavailable",
                    "ResourceManager.GetAll" + name + "() failed: " + exception.Message);
                return null;
            }
        }

        public string GetItemStableId(object item)
        {
            return ReadStringMember(_itemNameField, item);
        }

        public string GetItemDescription(object item)
        {
            return ReadStringMember(_itemDescriptionField, item);
        }

        public string GetItemDocs(object item)
        {
            return ReadStringMember(_itemDocsField, item);
        }

        public int? GetItemDlc(object item)
        {
            return ReadIntMember(_itemDlcField, item);
        }

        public int? GetItemId(object item)
        {
            return ReadIntMember(_itemIdField, item);
        }

        public bool? GetItemEnabled(object item)
        {
            return ReadBoolMember(_itemEnabledField, item);
        }

        public double? GetItemPriority(object item)
        {
            return ReadDoubleMember(_itemPriorityField, item);
        }

        public string GetEntityStableId(object entity)
        {
            return ReadStringMember(_entityNameField, entity);
        }

        public string GetEntityDescription(object entity)
        {
            return ReadStringMember(_entityDescriptionField, entity);
        }

        public string GetEntityDocs(object entity)
        {
            return ReadStringMember(_entityDocsField, entity);
        }

        public int? GetEntityDlc(object entity)
        {
            return ReadIntMember(_entityDlcField, entity);
        }

        public bool? GetEntityCanBePlanted(object entity)
        {
            return ReadBoolMember(_entityCanBePlantedField, entity);
        }

        public bool? GetEntityCanBeOverplanted(object entity)
        {
            return ReadBoolMember(_entityCanBeOverplantedField, entity);
        }

        public bool? GetEntityCanBeSwapped(object entity)
        {
            return ReadBoolMember(_entityCanBeSwappedField, entity);
        }

        public double? GetEntityMeanGrowTime(object entity)
        {
            return ReadDoubleMember(_entityMeanGrowTimeField, entity);
        }

        public double? GetEntityGrowTimeDeviationPercent(object entity)
        {
            return ReadDoubleMember(_entityGrowTimeDeviationField, entity);
        }

        public IEnumerable GetEntityPlaceableOn(object entity)
        {
            return GetMemberValue(_entityPlaceableOnField, entity) as IEnumerable;
        }

        public string GetEntityDropItem(object entity)
        {
            return ReadStringMember(_entityDropItemField, entity);
        }

        public double? GetEntityDropAmount(object entity)
        {
            return ReadDoubleMember(_entityDropAmountField, entity);
        }

        public string GetGroundStableId(object ground)
        {
            return ReadStringMember(_groundNameField, ground);
        }

        public string GetGroundDescription(object ground)
        {
            return ReadStringMember(_groundDescriptionField, ground);
        }

        public string GetGroundDocs(object ground)
        {
            return ReadStringMember(_groundDocsField, ground);
        }

        public int? GetGroundDlc(object ground)
        {
            return ReadIntMember(_groundDlcField, ground);
        }

        public bool? GetGroundAllowedToPlaceManually(object ground)
        {
            return ReadBoolMember(_groundAllowedToPlaceManuallyField, ground);
        }

        public bool? GetGroundIsTillable(object ground)
        {
            return ReadBoolMember(_groundIsTillableField, ground);
        }

        public bool? GetGroundIsPushable(object ground)
        {
            return ReadBoolMember(_groundIsPushableField, ground);
        }

        public string GetGroundDropItem(object ground)
        {
            return ReadStringMember(_groundDropItemField, ground);
        }

        public double? GetGroundDropAmount(object ground)
        {
            return ReadDoubleMember(_groundDropAmountField, ground);
        }

        public int? GetGroundMaxHardness(object ground)
        {
            return ReadIntMember(_groundMaxHardnessField, ground);
        }

        public int? GetGroundStability(object ground)
        {
            return ReadIntMember(_groundStabilityField, ground);
        }

        public string GetUnlockDescription(object unlock)
        {
            return ReadStringMember(_unlockDescriptionField, unlock);
        }

        public object GetUnlockBaseCostBlock(object unlock)
        {
            return GetMemberValue(_unlockCostField, unlock);
        }

        public IEnumerable GetUnlockMultiCostBlocks(object unlock)
        {
            return GetMemberValue(_unlockMultiCostField, unlock) as IEnumerable;
        }

        public IDictionary GetBuiltinFunctions()
        {
            return ReadStaticDictionary(_builtinFunctionsProperty, "Functions");
        }

        public IDictionary GetBuiltinMethods()
        {
            return ReadStaticDictionary(_builtinMethodsProperty, "Methods");
        }

        private IDictionary ReadStaticDictionary(PropertyInfo property, string name)
        {
            if (property == null)
            {
                return null;
            }

            try
            {
                return property.GetValue(null, null) as IDictionary;
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "rules_functions_unavailable",
                    "BuiltinFunctions." + name + " could not be read: " + exception.Message);
                return null;
            }
        }

        public IList<string> GetFunctionParamNames(object function)
        {
            var result = new List<string>();
            if (function == null || _functionNodeType == null)
            {
                return result;
            }

            var syntaxTree = GetMemberValue(_pyFunctionSyntaxTreeField, function);
            if (syntaxTree == null || !_functionNodeType.IsInstanceOfType(syntaxTree))
            {
                return result;
            }

            var names = GetMemberValue(_functionNodeParamNamesField, syntaxTree) as IEnumerable;
            if (names == null)
            {
                return result;
            }

            foreach (var name in names)
            {
                var text = name as string;
                if (!string.IsNullOrEmpty(text))
                {
                    result.Add(text);
                }
            }

            return result;
        }

        public string LocalizeName(string stableId)
        {
            if (string.IsNullOrEmpty(stableId))
            {
                return null;
            }

            if (_localizerLocalizeMethod == null)
            {
                return stableId;
            }

            try
            {
                var localized = _localizerLocalizeMethod.Invoke(
                    null,
                    new object[] { stableId }) as string;
                if (!string.IsNullOrWhiteSpace(localized) && localized[0] != '@')
                {
                    return localized;
                }
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "display_name_unavailable",
                    "Could not localize a display name: " + exception.Message);
            }

            return stableId;
        }

        public object GetUnlock(string name)
        {
            if (_getUnlockMethod == null || string.IsNullOrEmpty(name))
            {
                return null;
            }

            try
            {
                return _getUnlockMethod.Invoke(null, new object[] { name });
            }
            catch (Exception exception)
            {
                WarnOnce("unlock_lookup_failed", "ResourceManager.GetUnlock() failed: " + exception.Message);
                return null;
            }
        }

        public string GetUnlockName(object unlock)
        {
            return GetFieldValue(_unlockNameField, unlock) as string;
        }

        public string GetUnlockParent(object unlock)
        {
            return GetFieldValue(_unlockParentField, unlock) as string;
        }

        public int? GetUnlockMaxLevel(object unlock)
        {
            var value = GetFieldValue(_unlockMaxLevelField, unlock);
            if (value is int)
            {
                return (int)value;
            }

            return null;
        }

        public int? GetUnlockDlc(object unlock)
        {
            var value = GetFieldValue(_unlockDlcField, unlock);
            if (value == null)
            {
                return null;
            }

            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }

        public string GetUnlockDocs(object unlock)
        {
            return GetMemberValue(_unlockDocsMember, unlock) as string;
        }

        /// <summary>
        /// Reads UnlockSO.additionalUnlockRequirement (unlockName + level). The
        /// requirement is a reference type in build 26732695, but null-safe
        /// member reads also cover a struct field.
        /// </summary>
        public bool TryGetUnlockAdditionalRequirement(
            object unlock,
            out string name,
            out int level)
        {
            name = null;
            level = 0;

            var requirement = GetMemberValue(_unlockAdditionalRequirementMember, unlock);
            if (requirement == null)
            {
                return false;
            }

            var nameValue = GetMemberValue(_additionalRequirementNameMember, requirement) as string;
            if (string.IsNullOrEmpty(nameValue))
            {
                return false;
            }

            name = nameValue;
            var levelValue = GetMemberValue(_additionalRequirementLevelMember, requirement);
            if (levelValue != null)
            {
                try
                {
                    level = Convert.ToInt32(levelValue, CultureInfo.InvariantCulture);
                }
                catch
                {
                    level = 0;
                }
            }

            return true;
        }

        public string GetUnlockDisplayName(object unlock)
        {
            var name = GetUnlockName(unlock);
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            if (_localizerLocalizeMethod == null)
            {
                return name;
            }

            try
            {
                var localized = _localizerLocalizeMethod.Invoke(
                    null,
                    new object[] { name }) as string;
                if (!string.IsNullOrWhiteSpace(localized) && localized[0] != '@')
                {
                    return localized;
                }
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "unlock_display_name_unavailable",
                    "Could not localize an unlock display name: " + exception.Message);
            }

            return name;
        }

        public IDictionary GetUnlocks(object mainSim)
        {
            if (_getUnlocksMethod == null || mainSim == null)
            {
                return null;
            }

            try
            {
                return _getUnlocksMethod.Invoke(mainSim, null) as IDictionary;
            }
            catch (Exception exception)
            {
                WarnOnce("unlocks_unavailable", "MainSim.GetUnlocks() failed: " + exception.Message);
                return null;
            }
        }

        public IEnumerable GetUnlockedKeywords(object mainSim)
        {
            if (_getUnlockedKeywordsMethod == null || mainSim == null)
            {
                return null;
            }

            try
            {
                return _getUnlockedKeywordsMethod.Invoke(mainSim, null) as IEnumerable;
            }
            catch (Exception exception)
            {
                WarnOnce("keywords_unavailable", "MainSim.GetUnlockedKeywords() failed: " + exception.Message);
                return null;
            }
        }

        public double? GetCurrentTimeSeconds(object mainSim)
        {
            if (_getCurrentTimeMethod == null || mainSim == null || _durationSecondsProperty == null)
            {
                return null;
            }

            try
            {
                var duration = _getCurrentTimeMethod.Invoke(mainSim, null);
                if (duration == null)
                {
                    return null;
                }

                var value = _durationSecondsProperty.GetValue(duration, null);
                if (value is double)
                {
                    return (double)value;
                }
            }
            catch (Exception exception)
            {
                WarnOnce("time_unavailable", "MainSim.GetCurrentTime() failed: " + exception.Message);
            }

            return null;
        }

        public Vector2Int? GetWorldSize(object mainSim)
        {
            if (_getWorldSizeMethod == null || mainSim == null)
            {
                return null;
            }

            try
            {
                var value = _getWorldSizeMethod.Invoke(mainSim, null);
                if (value is Vector2Int)
                {
                    return (Vector2Int)value;
                }
            }
            catch (Exception exception)
            {
                WarnOnce("world_unavailable", "MainSim.GetWorldSize() failed: " + exception.Message);
            }

            return null;
        }

        public object GetActiveCodeWindow(object mainSim)
        {
            return GetFieldValue(_activeCodeWindowField, mainSim);
        }

        public string GetCodeWindowFileName(object window)
        {
            return GetFieldValue(_codeWindowFileNameField, window) as string;
        }

        public string GetCodeWindowErrorString(object window)
        {
            return GetFieldValue(_codeWindowErrorStringField, window) as string;
        }

        public int? GetCodeWindowErrorStartIndex(object window)
        {
            var value = GetFieldValue(_codeWindowErrorStartIndexField, window);
            if (value is int)
            {
                return (int)value;
            }

            return null;
        }

        public string GetLoggerOutput(object mainSim)
        {
            if (_getOutputStringMethod == null || mainSim == null)
            {
                return null;
            }

            try
            {
                var logger = GetFieldValue(_loggerField, mainSim);
                if (logger == null)
                {
                    return null;
                }

                return _getOutputStringMethod.Invoke(logger, null) as string;
            }
            catch (Exception exception)
            {
                WarnOnce("last_error_unavailable", "Logger.GetOutputString() failed: " + exception.Message);
                return null;
            }
        }

        public object GetLogger(object mainSim)
        {
            return GetFieldValue(_loggerField, mainSim);
        }

        /// <summary>
        /// Returns the newest line in Logger.output (a LinkedList&lt;string&gt;).
        /// Called from Logger.OnOutputChanged while the logger holds its own
        /// output lock on the game thread.
        /// </summary>
        public string GetLastLoggerOutput(object logger)
        {
            if (_loggerOutputField == null || logger == null)
            {
                return null;
            }

            try
            {
                var output = _loggerOutputField.GetValue(logger) as LinkedList<string>;
                if (output == null || output.Last == null)
                {
                    return null;
                }

                return output.Last.Value;
            }
            catch (Exception exception)
            {
                WarnOnce("logger_output_unavailable", "Logger.output could not be read: " + exception.Message);
                return null;
            }
        }

        public bool CanReadLoggerOutputLine
        {
            get { return _loggerOutputField != null; }
        }

        public Delegate CreateOutputChangedHandler(Action action)
        {
            if (action == null || _loggerOutputChangedType == null)
            {
                return null;
            }

            try
            {
                return Delegate.CreateDelegate(_loggerOutputChangedType, action.Target, action.Method);
            }
            catch (Exception exception)
            {
                WarnOnce("logger_event_unavailable", "Could not create a Logger.OnOutputChanged handler: " + exception.Message);
                return null;
            }
        }

        public bool AddOutputChanged(object logger, Delegate handler)
        {
            return InvokeOutputChangedHandler(_loggerAddOutputChangedMethod, logger, handler, "subscribe");
        }

        public bool RemoveOutputChanged(object logger, Delegate handler)
        {
            return InvokeOutputChangedHandler(_loggerRemoveOutputChangedMethod, logger, handler, "unsubscribe");
        }

        private bool InvokeOutputChangedHandler(
            MethodInfo method,
            object logger,
            Delegate handler,
            string operation)
        {
            if (method == null || logger == null || handler == null)
            {
                return false;
            }

            try
            {
                method.Invoke(logger, new object[] { handler });
                return true;
            }
            catch (Exception exception)
            {
                WarnOnce(
                    "logger_event_unavailable",
                    "Could not " + operation + " Logger.OnOutputChanged: " + exception.Message);
                return false;
            }
        }

        public MethodInfo GetLoggerLogErrorMethod()
        {
            return _loggerLogErrorMethod;
        }

        public MethodInfo GetLoggerLogWarningMethod()
        {
            return _loggerLogWarningMethod;
        }

        public MethodInfo GetLoggerWriteLogMethod()
        {
            return _loggerWriteLogMethod;
        }

        public void ClearLogger(object logger)
        {
            if (_clearLoggerMethod == null || logger == null)
            {
                return;
            }

            _clearLoggerMethod.Invoke(logger, null);
        }

        public object ParseCodeWindow(object window)
        {
            if (_parseMethod == null)
            {
                throw new InvalidOperationException("CodeWindow.Parse binding is missing");
            }

            return _parseMethod.Invoke(window, null);
        }

        public void StartMainExecution(object mainSim, object window, object node, bool stepByStep)
        {
            if (_startMainExecutionMethod == null)
            {
                throw new InvalidOperationException("MainSim.StartMainExecution binding is missing");
            }

            _startMainExecutionMethod.Invoke(mainSim, new object[] { window, node, stepByStep });
        }

        public void StopMainExecution(object mainSim)
        {
            if (_stopMainExecutionMethod == null)
            {
                throw new InvalidOperationException("MainSim.StopMainExecution binding is missing");
            }

            _stopMainExecutionMethod.Invoke(mainSim, null);
        }

        public string GetItemName(int itemId)
        {
            if (_getItemNameMethod == null)
            {
                return null;
            }

            try
            {
                return _getItemNameMethod.Invoke(null, new object[] { itemId }) as string;
            }
            catch (Exception exception)
            {
                WarnOnce("item_name_unavailable", "StringIds.GetItemName() failed: " + exception.Message);
                return null;
            }
        }

        public string CleanErrorText(string text)
        {
            if (string.IsNullOrEmpty(text) || _removeSyntaxTagsMethod == null)
            {
                return text;
            }

            try
            {
                return _removeSyntaxTagsMethod.Invoke(null, new object[] { text }) as string;
            }
            catch
            {
                return text;
            }
        }

        public int? GetDroneId(object drone)
        {
            if (_droneIdProperty == null || drone == null)
            {
                return null;
            }

            try
            {
                var value = _droneIdProperty.GetValue(drone, null);
                if (value is int)
                {
                    return (int)value;
                }
            }
            catch (Exception exception)
            {
                WarnOnce("drone_id_unavailable", "Drone.DroneId could not be read: " + exception.Message);
            }

            return null;
        }

        public bool GetDronePosition(object drone, out int x, out int y, out int z)
        {
            x = 0;
            y = 0;
            z = 0;

            if (drone == null)
            {
                return false;
            }

            var position = GetFieldValue(_dronePosField, drone);
            if (!(position is Vector2Int))
            {
                return false;
            }

            var vector = (Vector2Int)position;
            x = vector.x;
            y = vector.y;

            var depth = GetFieldValue(_droneDepthField, drone);
            if (depth is int)
            {
                z = (int)depth;
            }

            return true;
        }

        public string GetDroneHatName(object drone)
        {
            var hat = GetFieldValue(_droneHatField, drone);
            if (hat == null)
            {
                return null;
            }

            var hatSo = GetPropertyValue(_hatSoProperty, hat);
            var name = GetFieldValue(_hatNameField, hatSo) as string;
            return string.IsNullOrEmpty(name) ? null : name;
        }

        public string GetDroneState(object drone)
        {
            var value = GetFieldValue(_droneStateField, drone);
            return value == null ? null : value.ToString();
        }

        public MethodInfo GetSimulationRunNextStepMethod()
        {
            if (_simulationType == null || _durationType == null)
            {
                return null;
            }

            return _simulationType.GetMethod(
                "RunNextStep",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { _durationType, typeof(object), typeof(bool) },
                null);
        }

        public bool IsInGame()
        {
            var mainSim = GetMainSim();
            if (mainSim == null)
            {
                return false;
            }

            var workspace = GetWorkspace(mainSim);
            if (workspace == null)
            {
                return false;
            }

            var menu = GetFieldValue(_menuField, mainSim);
            if (menu == null)
            {
                return true;
            }

            if (_menuGameObjectField == null)
            {
                return false;
            }

            var menuObject = GetFieldValue(_menuGameObjectField, menu) as GameObject;
            return menuObject == null || !menuObject.activeInHierarchy;
        }

        public string GetSaveDir()
        {
            if (_optionGetStringMethod == null || _getPathOfSaveDirectoryMethod == null)
            {
                return null;
            }

            try
            {
                var saveName = _optionGetStringMethod.Invoke(null, new object[] { "activeSave", null }) as string;
                if (string.IsNullOrEmpty(saveName))
                {
                    return null;
                }

                return _getPathOfSaveDirectoryMethod.Invoke(null, new object[] { saveName }) as string;
            }
            catch (Exception exception)
            {
                WarnOnce("save_dir_unavailable", "Could not resolve the active save directory: " + exception.Message);
                return null;
            }
        }

        public string GetLanguage()
        {
            if (_localizerLangProperty == null)
            {
                return null;
            }

            try
            {
                return _localizerLangProperty.GetValue(null, null) as string;
            }
            catch (Exception exception)
            {
                WarnOnce("language_unavailable", "Localizer.Lang could not be read: " + exception.Message);
                return null;
            }
        }

        public string GetDocsDir()
        {
            var language = GetLanguage();
            if (string.IsNullOrEmpty(language))
            {
                return null;
            }

            var streamingAssets = Application.streamingAssetsPath;
            if (string.IsNullOrEmpty(streamingAssets))
            {
                return null;
            }

            return Path.Combine(streamingAssets, "Languages", language, "docs").Replace('\\', '/');
        }

        public string GetGameVersion()
        {
            return Application.version;
        }

        public string GetGameBuild()
        {
            if (!string.IsNullOrEmpty(_cachedGameBuild))
            {
                return _cachedGameBuild;
            }

            if (_steamGetAppBuildIdMethod == null)
            {
                return null;
            }

            try
            {
                var value = _steamGetAppBuildIdMethod.Invoke(null, null);
                var build = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                if (build > 0)
                {
                    _cachedGameBuild = build.ToString(CultureInfo.InvariantCulture);
                    return _cachedGameBuild;
                }
            }
            catch (Exception exception)
            {
                if (!_gameBuildFailureLogged)
                {
                    _gameBuildFailureLogged = true;
                    _log.LogWarning("SteamApps.GetAppBuildId() failed: " + exception.Message);
                }
            }

            return null;
        }

        public object GetWindow(object workspace, string name)
        {
            var windows = GetCodeWindows(workspace);
            if (windows == null || !windows.Contains(name))
            {
                return null;
            }

            return windows[name];
        }

        public bool TryGetWindow(object workspace, string name, out object window)
        {
            window = GetWindow(workspace, name);
            return window != null;
        }

        /// <summary>
        /// Reads the in-memory code of an open window. Returns false only when the
        /// window does not exist; missing bindings or an unreadable CodeInput.text
        /// throw so the caller can report unsupported instead of an empty file.
        /// </summary>
        public bool TryGetCodeWindowContent(
            object workspace,
            string name,
            out string content,
            out bool running)
        {
            content = null;
            running = false;

            var window = GetWindow(workspace, name);
            if (window == null)
            {
                return false;
            }

            var codeInput = GetCodeWindowCodeInput(window);
            if (codeInput == null)
            {
                WarnOnce(
                    "code_input_unavailable",
                    "CodeWindow.CodeInput is null for " + name + ".");
                throw new InvalidOperationException("CodeWindow.CodeInput is unavailable for " + name + ".");
            }

            content = GetPropertyValue(_codeInputTextProperty, codeInput) as string;
            if (content == null)
            {
                WarnOnce(
                    "code_input_text_unavailable",
                    "CodeInput.text could not be read for " + name + ".");
                throw new InvalidOperationException("CodeInput.text could not be read for " + name + ".");
            }

            running = IsWindowExecuting(window);
            return true;
        }

        private object GetCodeWindowCodeInput(object window)
        {
            if (_codeWindowCodeInputProperty != null)
            {
                return GetPropertyValue(_codeWindowCodeInputProperty, window);
            }

            return GetFieldValue(_codeWindowCodeInputField, window);
        }

        public List<string> GetCodeWindowNames(object workspace)
        {
            var result = new List<string>();
            var windows = GetCodeWindows(workspace);
            if (windows == null)
            {
                return result;
            }

            foreach (DictionaryEntry entry in windows)
            {
                var key = entry.Key as string;
                if (key != null)
                {
                    result.Add(key);
                }
            }

            return result;
        }

        public string FindCodeWindowName(object workspace, string name)
        {
            foreach (var key in GetCodeWindowNames(workspace))
            {
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }
            }

            return null;
        }

        public void ApplyExternalCode(object window, string code)
        {
            if (_applyExternalCodeMethod == null)
            {
                throw new InvalidOperationException("CodeWindow.ApplyExternalCode binding is missing");
            }

            _applyExternalCodeMethod.Invoke(window, new object[] { code });
        }

        public void Parse(object window)
        {
            if (_parseMethod == null)
            {
                throw new InvalidOperationException("CodeWindow.Parse binding is missing");
            }

            _parseMethod.Invoke(window, null);
        }

        public void OpenCodeWindow(object workspace, string name, string code, Vector2 offset, Vector2 size)
        {
            if (_openCodeWindowMethod == null)
            {
                throw new InvalidOperationException("Workspace.OpenCodeWindow binding is missing");
            }

            _openCodeWindowMethod.Invoke(workspace, new object[] { name, code, offset, size });
        }

        public bool IsWindowExecuting(object window)
        {
            if (_codeWindowIsExecutingField == null || window == null)
            {
                return false;
            }

            try
            {
                var value = _codeWindowIsExecutingField.GetValue(window);
                return value is bool && (bool)value;
            }
            catch
            {
                return false;
            }
        }

        public bool TryCloseWindow(object codeWindow)
        {
            if (codeWindow == null || _windowType == null || _closeMethod == null)
            {
                return false;
            }

            try
            {
                object windowComponent = codeWindow;
                if (!_windowType.IsInstanceOfType(codeWindow))
                {
                    var getComponent = codeWindow.GetType().GetMethod("GetComponent", new[] { typeof(Type) });
                    if (getComponent == null)
                    {
                        return false;
                    }

                    windowComponent = getComponent.Invoke(codeWindow, new object[] { _windowType });
                }

                if (windowComponent == null)
                {
                    return false;
                }

                _closeMethod.Invoke(windowComponent, null);
                return true;
            }
            catch (Exception exception)
            {
                WarnOnce("close_window_failed", "Could not close a code window: " + exception.Message);
                return false;
            }
        }

        private IDictionary GetCodeWindows(object workspace)
        {
            if (_codeWindowsField == null || workspace == null)
            {
                return null;
            }

            try
            {
                return _codeWindowsField.GetValue(workspace) as IDictionary;
            }
            catch (Exception exception)
            {
                WarnOnce("code_windows_unavailable", "Workspace.codeWindows could not be read: " + exception.Message);
                return null;
            }
        }

        private void ResolveGridCellBindings()
        {
            var cellType = _gridCellsMember == null
                ? null
                : GetMemberType(_gridCellsMember);
            cellType = cellType == null ? null : cellType.GetElementType();
            if (cellType == null)
            {
                if (_gridManagerType != null && _gridCellsMember != null)
                {
                    AddMissingBinding(_gridManagerType.Name, "cells[]");
                }

                return;
            }

            _gridCellEntityMember = ResolveMember(cellType, "entity");
            _gridCellWaterMember = ResolveMember(cellType, "waterVolume");
            _gridCellDepthMember = ResolveMember(cellType, "depth");
        }

        private void ResolveGridGroundBindings()
        {
            _gridGroundDataMember = ResolveMember(_gridManagerType, "groundData");
            var groundDataType = _gridGroundDataMember == null
                ? null
                : GetMemberType(_gridGroundDataMember);
            if (groundDataType == null)
            {
                return;
            }

            _groundDataSizeXyMember = ResolveMember(groundDataType, "sizexy");
            _groundDataChunkAtMethod = ResolveMethod(
                groundDataType,
                "ChunkAt",
                new[] { typeof(int) });
            if (_groundDataChunkAtMethod == null)
            {
                return;
            }

            var chunkType = _groundDataChunkAtMethod.ReturnType;
            if (chunkType.IsByRef)
            {
                chunkType = chunkType.GetElementType();
            }

            if (chunkType == null)
            {
                return;
            }

            _groundChunkStartingDepthMember = ResolveMember(chunkType, "startingDepth");
            _groundChunkTilesMember = ResolveMember(chunkType, "tiles");
            var groundType = _groundChunkTilesMember == null
                ? null
                : GetMemberType(_groundChunkTilesMember);
            groundType = groundType == null ? null : groundType.GetElementType();
            if (groundType != null)
            {
                _groundGroundSoMember = ResolveMember(groundType, "groundSo");
            }

            if (_groundSoType != null)
            {
                _groundSoObjectNameMember = ResolveMember(_groundSoType, "objectName");
            }
        }

        private void ResolveGridEntityBindings()
        {
            var entityType = _gridCellEntityMember == null
                ? null
                : GetMemberType(_gridCellEntityMember);
            if (entityType == null)
            {
                return;
            }

            _entityObjectSoMember = ResolveMember(entityType, "objectSO");
            var entitySoType = _entityObjectSoMember == null
                ? null
                : GetMemberType(_entityObjectSoMember);
            if (entitySoType != null)
            {
                _entitySoObjectNameMember = ResolveMember(entitySoType, "objectName");
            }

            _entityHarvestableMember = ResolveMember(entityType, "Harvestable");
            if (_growableType != null)
            {
                _growableGrownPercentMember = ResolveMember(_growableType, "GrownPercent");
                _growableHarvestableMember = ResolveMember(_growableType, "Harvestable");
            }
        }

        private MemberInfo ResolveMember(Type type, string name)
        {
            if (type == null)
            {
                return null;
            }

            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            MemberInfo member = type.GetField(name, flags);
            if (member == null)
            {
                member = type.GetProperty(name, flags);
            }

            if (member == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return member;
        }

        private static Type GetMemberType(MemberInfo member)
        {
            var field = member as FieldInfo;
            if (field != null)
            {
                return field.FieldType;
            }

            var property = member as PropertyInfo;
            return property == null ? null : property.PropertyType;
        }

        private static object GetMemberValue(MemberInfo member, object instance)
        {
            if (member == null || instance == null)
            {
                return null;
            }

            try
            {
                var field = member as FieldInfo;
                if (field != null)
                {
                    return field.GetValue(instance);
                }

                var property = member as PropertyInfo;
                if (property != null &&
                    property.CanRead &&
                    property.GetIndexParameters().Length == 0)
                {
                    return property.GetValue(instance, null);
                }
            }
            catch
            {
                // The caller reports missing values as null plus compat warnings.
            }

            return null;
        }

        private static double? ReadDoubleMember(MemberInfo member, object instance)
        {
            var value = GetMemberValue(member, instance);
            if (value == null)
            {
                return null;
            }

            try
            {
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (!double.IsNaN(number) && !double.IsInfinity(number))
                {
                    return number;
                }
            }
            catch
            {
                // Keep the value null when the game field is not numeric.
            }

            return null;
        }

        private static string ReadStringMember(MemberInfo member, object instance)
        {
            var value = GetMemberValue(member, instance);
            return value as string;
        }

        private static bool? ReadBoolMember(MemberInfo member, object instance)
        {
            var value = GetMemberValue(member, instance);
            if (value is bool)
            {
                return (bool)value;
            }

            return null;
        }

        private static int? ReadIntMember(MemberInfo member, object instance)
        {
            var value = GetMemberValue(member, instance);
            if (value == null)
            {
                return null;
            }

            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }

        private static object GetFieldValue(FieldInfo field, object instance)
        {
            if (field == null || instance == null)
            {
                return null;
            }

            try
            {
                return field.GetValue(instance);
            }
            catch
            {
                return null;
            }
        }

        private static object GetPropertyValue(PropertyInfo property, object instance)
        {
            if (property == null || instance == null || !property.CanRead)
            {
                return null;
            }

            try
            {
                return property.GetValue(instance, null);
            }
            catch
            {
                return null;
            }
        }

        private Type FindType(string fullName, string assemblyName)
        {
            try
            {
                var type = Type.GetType(fullName + ", " + assemblyName, false);
                if (type != null)
                {
                    return type;
                }

                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    type = assembly.GetType(fullName, false);
                    if (type != null)
                    {
                        return type;
                    }
                }

                return Assembly.Load(assemblyName).GetType(fullName, false);
            }
            catch (Exception exception)
            {
                _log.LogDebug("Type lookup failed for " + fullName + ": " + exception.Message);
                return null;
            }
        }

        private PropertyInfo ResolveStaticProperty(Type type, string name)
        {
            if (type == null)
            {
                return null;
            }

            var property = type.GetProperty(
                name,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (property == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return property;
        }

        private FieldInfo ResolveField(Type type, string name, bool isStatic)
        {
            if (type == null)
            {
                return null;
            }

            var flags = (isStatic ? BindingFlags.Static : BindingFlags.Instance) |
                        BindingFlags.Public |
                        BindingFlags.NonPublic;
            var field = type.GetField(name, flags);
            if (field == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return field;
        }

        private PropertyInfo ResolveProperty(Type type, string name)
        {
            if (type == null)
            {
                return null;
            }

            var property = type.GetProperty(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return property;
        }

        private MethodInfo ResolveMethod(Type type, string name, Type[] parameterTypes)
        {
            if (type == null)
            {
                return null;
            }

            if (parameterTypes != null)
            {
                foreach (var parameterType in parameterTypes)
                {
                    if (parameterType == null)
                    {
                        AddMissingBinding(type.Name, name);
                        return null;
                    }
                }
            }

            var method = type.GetMethod(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                parameterTypes,
                null);
            if (method == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return method;
        }

        private MethodInfo ResolveStaticMethod(Type type, string name, Type[] parameterTypes)
        {
            if (type == null)
            {
                return null;
            }

            var method = type.GetMethod(
                name,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                parameterTypes,
                null);
            if (method == null)
            {
                AddMissingBinding(type.Name, name);
            }

            return method;
        }

        private void RequireType(Type type, string assemblyName, string typeName)
        {
            if (type == null)
            {
                AddWarning(
                    "compat_missing_type",
                    "Type " + typeName + " was not found in " + assemblyName + ".dll.",
                    new Dictionary<string, object>
                    {
                        { "assembly", assemblyName },
                        { "type", typeName }
                    });
            }
        }

        private void AddMissingBinding(string typeName, string memberName)
        {
            AddWarning(
                "compat_missing_binding",
                typeName + "." + memberName + " was not found.",
                new Dictionary<string, object>
                {
                    { "type", typeName },
                    { "member", memberName }
                });
        }

        private void WarnOnce(string code, string message)
        {
            AddWarning(code, message, null);
        }

        private void AddWarning(string code, string message, object details)
        {
            lock (_warningLock)
            {
                foreach (var warning in _warnings)
                {
                    if (string.Equals(warning.Code, code, StringComparison.Ordinal) &&
                        string.Equals(warning.Message, message, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                _warnings.Add(new WarningInfo(code, message, details));
            }
        }
    }
}
