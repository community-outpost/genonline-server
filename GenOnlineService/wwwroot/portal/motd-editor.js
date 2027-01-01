export function getSelection(element) {
  return [element.selectionStart, element.selectionEnd];
}

// Only the changed middle is replaced, through insertText, so Ctrl+Z undoes a toolbar edit like typing
export function setValue(element, value, start, end) {
  const old = element.value;
  let head = 0;
  while (head < old.length && head < value.length && old[head] === value[head]) {
    head++;
  }
  let tail = 0;
  while (tail < old.length - head && tail < value.length - head && old[old.length - 1 - tail] === value[value.length - 1 - tail]) {
    tail++;
  }
  const insert = value.slice(head, value.length - tail);
  element.focus();
  element.setSelectionRange(head, old.length - tail);
  if (head < old.length - tail || insert.length > 0) {
    document.execCommand(insert.length > 0 ? "insertText" : "delete", false, insert);
  }
  if (element.value !== value) {
    element.value = value;
  }
  element.setSelectionRange(start, end);
}

const shortcuts = { b: "bold", k: "link", h: "heading" };

export function attach(element, dotNetRef) {
  element.addEventListener("keydown", (event) => {
    const tool = shortcuts[event.key.toLowerCase()];
    if (tool && (event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey) {
      event.preventDefault();
      // the sidebar listens for Ctrl+B on the document and would collapse
      event.stopPropagation();
      dotNetRef.invokeMethodAsync("ToolFromKeyboard", tool);
    }
  });
}

export function click(element) {
  element.value = "";
  element.click();
}
