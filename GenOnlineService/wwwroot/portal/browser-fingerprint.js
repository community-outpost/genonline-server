(function () {
	if (!window.FingerprintJS) {
		return;
	}
	// monitoring is off so the library never contacts the vendor
	FingerprintJS.load({ monitoring: false })
		.then(function (agent) { return agent.get(); })
		.then(function (result) {
			var field = document.getElementById("fp_visitor_id");
			if (field) {
				field.value = result.visitorId;
			}
			// a provider button or the passkey button posts no field of ours: the sign-in reads this cookie instead
			document.cookie = "go_fp=" + encodeURIComponent(result.visitorId) + "; path=/; max-age=1800; SameSite=Lax" + (location.protocol === "https:" ? "; Secure" : "");
		})
		.catch(function () { });
})();
