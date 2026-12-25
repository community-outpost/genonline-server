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

namespace GenOnlineService
{
	// The translator of this service, or none while translation is not set up
	public sealed class ChatTranslation(ChatTranslator? translator)
	{
		// shortcut: for match chat, which does not take it by constructor yet; Program sets it, gone when match chat is converted
		public static ChatTranslation Shared { get; set; } = new(null);

		public ChatTranslator? Translator => translator;

		// Fire and forget, every failure ends in ProcessAsync as a log line
		public void Fire(ChatMessage stored, IEnumerable<long>? audience)
		{
			if (translator != null)
			{
				_ = Task.Run(() => translator.ProcessAsync(stored, audience?.ToArray()));
			}
		}
	}
}
