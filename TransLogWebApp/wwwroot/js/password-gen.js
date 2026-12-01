// "Generate password" button: <button data-generate-password="idOfTheBox">. Fills the box with 8 easy-to-type
// characters (no 0/O, 1/l/i look-alikes) from the browser's secure random numbers.
document.querySelectorAll('[data-generate-password]').forEach(function (button) {
    var box = document.getElementById(button.getAttribute('data-generate-password'));
    if (!box) { return; }

    var alphabet = 'abcdefghjkmnpqrstuvwxyz23456789'; // 31 characters
    var limit = 248;                                   // 31 * 8: values at or above this are skipped so every character is equally likely

    function pick() {
        var one = new Uint8Array(1);
        do { crypto.getRandomValues(one); } while (one[0] >= limit);
        return alphabet.charAt(one[0] % alphabet.length);
    }

    button.addEventListener('click', function () {
        var text = '';
        for (var i = 0; i < 8; i++) { text += pick(); }
        box.value = text;
        box.dispatchEvent(new Event('input', { bubbles: true }));
    });
});
