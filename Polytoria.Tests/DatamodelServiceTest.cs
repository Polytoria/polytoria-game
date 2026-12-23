// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel.Services;
using System;
using System.Threading.Tasks;

namespace Polytoria.Tests;

public class DatamodelServiceTest
{
	[Fact]
	public async Task Test_HttpURLPass()
	{
		// -- Local test true -- //
		await HttpService.CheckURLPassAsync("https://example.com", true);
		await HttpService.CheckURLPassAsync("http://example.com", true);
		await HttpService.CheckURLPassAsync("http://localhost:8000", true);

		// Prevent access to non HTTP(S)
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("file://hello.txt", true));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("ftp://127.0.0.1:6942", true));

		// -- Local test false -- //

		// Prevent access to non HTTP(S)
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("file://hello.txt", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("ftp://127.0.0.1:6942", false));

		// Prevent access to private address ranges
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("http://localhost:8000", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("https://localhost:8000", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("https://127.0.0.1:8000", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("https://0.0.0.0:8000", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("https://127.0.0.1.nip.io:8000", false));
		await Assert.ThrowsAsync<InvalidOperationException>(() => HttpService.CheckURLPassAsync("https://0.0.0.0.nip.io:8000", false));

		// Normal access should pass in production
		await HttpService.CheckURLPassAsync("https://example.com", false);
	}
}
