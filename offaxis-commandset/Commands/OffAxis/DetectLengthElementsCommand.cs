using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Services.OffAxis;
using RevitMCPCommandSet.Utils.OffAxis;
using RevitMCPSDK.API.Base;

namespace RevitMCPCommandSet.Commands.OffAxis
{
    /// <summary>
    /// Audits wall lengths against the along-axis lattice (Pass C). Read-only: reports the free
    /// end, the distance to the lattice, the resulting length, and whether that length is actually
    /// a clean multiple of the quantum.
    /// </summary>
    public class DetectLengthElementsCommand : ExternalEventCommandBase
    {
        private DetectLengthElementsEventHandler _handler
        {
            get { return (DetectLengthElementsEventHandler)Handler; }
        }

        public override string CommandName
        {
            get { return "detect_length_elements"; }
        }

        public DetectLengthElementsCommand(UIApplication uiApp)
            : base(new DetectLengthElementsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.TargetIds = LengthCommandParams.ParseIntSet(parameters, "elementIds");
                _handler.Datum = LengthCommandParams.ParseDatum(parameters);
                _handler.DatumGridName = LengthCommandParams.ParseString(parameters, "datumGridName");

                if (parameters?["quantumInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["quantumInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("quantumInches must be a positive number");
                    _handler.QuantumInches = value;
                }

                if (parameters?["connectionToleranceFt"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["connectionToleranceFt"].ToString(), out value) || value <= 0.0)
                        throw new Exception("connectionToleranceFt must be a positive number");
                    _handler.ConnectionToleranceFt = value;
                }

                if (parameters?["limit"] != null)
                {
                    int value;
                    if (!int.TryParse(parameters["limit"].ToString(), out value) || value <= 0)
                        throw new Exception("limit must be a positive integer");
                    _handler.Limit = value;
                }

                if (parameters?["includeCurtainWalls"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["includeCurtainWalls"].ToString(), out value))
                        _handler.IncludeCurtainWalls = value;
                }

                if (RaiseAndWaitForCompletion(30000))
                {
                    return _handler.Result;
                }

                throw new TimeoutException("detect_length_elements operation timed out");
            }
            catch (Exception ex)
            {
                throw new Exception("Failed to detect length elements: " + ex.Message, ex);
            }
        }
    }
}
