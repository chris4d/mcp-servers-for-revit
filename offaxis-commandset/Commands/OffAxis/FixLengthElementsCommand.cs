using System;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Services.OffAxis;
using RevitMCPCommandSet.Utils.OffAxis;
using RevitMCPSDK.API.Base;

namespace RevitMCPCommandSet.Commands.OffAxis
{
    /// <summary>
    /// Quantizes wall lengths onto the along-axis lattice (Pass C) by moving only the end that is
    /// not connected to another wall, beam or column. Walls, grids and levels are never otherwise
    /// modified; every move is reported with the translation that undoes it.
    /// </summary>
    public class FixLengthElementsCommand : ExternalEventCommandBase
    {
        private FixLengthElementsEventHandler _handler
        {
            get { return (FixLengthElementsEventHandler)Handler; }
        }

        public override string CommandName
        {
            get { return "fix_length_elements"; }
        }

        public FixLengthElementsCommand(UIApplication uiApp)
            : base(new FixLengthElementsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.TargetIds = LengthCommandParams.ParseIntSet(parameters, "elementIds");
                _handler.Datum = LengthCommandParams.ParseDatum(parameters);
                _handler.DatumGridName = LengthCommandParams.ParseString(parameters, "datumGridName");
                _handler.Rounding = LengthCommandParams.ParseRounding(parameters);
                _handler.EndPolicy = LengthCommandParams.ParseEndPolicy(parameters);

                if (parameters?["quantumInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["quantumInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("quantumInches must be a positive number");
                    _handler.QuantumInches = value;
                }

                if (parameters?["maxMoveInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["maxMoveInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("maxMoveInches must be a positive number");
                    _handler.MaxMoveInches = value;
                }

                if (parameters?["insertClearanceFt"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["insertClearanceFt"].ToString(), out value) || value < 0.0)
                        throw new Exception("insertClearanceFt must be zero or greater");
                    _handler.InsertClearanceFt = value;
                }

                if (parameters?["connectionToleranceFt"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["connectionToleranceFt"].ToString(), out value) || value <= 0.0)
                        throw new Exception("connectionToleranceFt must be a positive number");
                    _handler.ConnectionToleranceFt = value;
                }

                if (parameters?["maxElements"] != null)
                {
                    int value;
                    if (!int.TryParse(parameters["maxElements"].ToString(), out value) || value <= 0)
                        throw new Exception("maxElements must be a positive integer");
                    _handler.MaxElementsPerRun = value;
                }

                if (parameters?["previewOnly"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["previewOnly"].ToString(), out value))
                        _handler.PreviewOnly = value;
                }

                if (parameters?["ignoreDimensionConstraints"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["ignoreDimensionConstraints"].ToString(), out value))
                        _handler.IgnoreDimensionConstraints = value;
                }

                if (parameters?["includeGrouped"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["includeGrouped"].ToString(), out value))
                        _handler.IncludeGrouped = value;
                }

                if (parameters?["includeCurtainWalls"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["includeCurtainWalls"].ToString(), out value))
                        _handler.IncludeCurtainWalls = value;
                }

                if (RaiseAndWaitForCompletion(60000))
                {
                    return _handler.Result;
                }

                throw new TimeoutException("fix_length_elements operation timed out");
            }
            catch (Exception ex)
            {
                throw new Exception("Failed to fix length elements: " + ex.Message, ex);
            }
        }
    }
}
