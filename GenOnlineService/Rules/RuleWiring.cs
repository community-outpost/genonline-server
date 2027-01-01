/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService.Rules
{
	public static class RuleWiring
	{
		// What a module needs to raise events; without the runner they wait for nobody, because no rule is live
		public static IServiceCollection AddRuleEvents(this IServiceCollection services)
		{
			services.TryAddSingleton<RuleRepository>();
			services.TryAddSingleton<RuleEngine>();
			services.TryAddSingleton<RuleEvents>();
			services.TryAddSingleton<RuleTextEvents>();
			return services;
		}

		// The rules themselves, in a host that has the moderation, the names and the address files
		public static IServiceCollection AddRules(this IServiceCollection services, IConfiguration settings) => services.AddRuleEvents()
			.AddSingleton(new RuleLimits(TimeSpan.FromSeconds(settings.GetValue("duplicate_window_s", 600)), settings.GetValue("breaker_actions_per_hour", 20)))
			.AddSingleton<RuleFactSources>()
			.AddSingleton<RuleSweepBoard>()
			.AddSingleton<RuleService>()
			.AddSingleton<RuleRunner>()
			.AddSingleton<RulePreview>()
			.AddSingleton<RuleSweeps>()
			.AddSingleton<RuleReadService>();
	}
}
