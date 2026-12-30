// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Web.Http;

namespace OpenTelemetry.Instrumentation.AspNet.Tests;

public sealed class VerifiedSelectionController : ApiController
{
    [HttpGet]
    [ActionName("Details")]
    public string FindOrder(int id) => "order";
}
